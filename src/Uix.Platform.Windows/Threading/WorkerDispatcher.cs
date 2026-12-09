using System.Diagnostics;
using System.Threading.Channels;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows.Threading;

/// <summary>Options for <see cref="WorkerDispatcher{TContext}"/>.</summary>
/// <param name="DefaultTimeout">Timeout for a call when the caller passes none.</param>
/// <param name="MaxAbandonedWorkers">How many hung workers may exist before calls fail fast.</param>
public sealed record WorkerDispatcherOptions(TimeSpan DefaultTimeout, int MaxAbandonedWorkers = 3);

/// <summary>
/// Serialises all work onto one dedicated thread that owns a <typeparamref name="TContext"/> (e.g. the UIA automation object).
/// Watchdog: if a running call exceeds its timeout the worker is abandoned (it may be stuck in a hung target app),
/// queued work moves to a fresh worker, and the caller gets a <see cref="TimeoutException"/> (ARCHITECTURE §6).
/// <para>
/// <see cref="ApartmentState.STA"/> workers (S16, MSAA) pump Win32 messages while they wait for work
/// (<c>MsgWaitForMultipleObjectsEx</c> + <c>PeekMessage</c>/<c>DispatchMessage</c>): COM objects of an STA are bound to its
/// thread, and COM delivers calls and releases to it through window messages. MTA workers just wait on their queue.
/// </para>
/// </summary>
public sealed class WorkerDispatcher<TContext> : IDisposable
    where TContext : IDisposable
{
    private readonly Func<TContext> _contextFactory;
    private readonly string _threadName;
    private readonly ApartmentState _apartment;
    private readonly WorkerDispatcherOptions _options;
    private readonly Lock _gate = new();
    private Worker _current;
    private readonly List<Thread> _abandonedThreads = [];
    private int _abandoned;
    private int _generation;
    private bool _disposed;

    public WorkerDispatcher(Func<TContext> contextFactory, string threadName, ApartmentState apartment, WorkerDispatcherOptions options)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _threadName = threadName;
        _apartment = apartment;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _current = StartWorker();
    }

    /// <summary>Number of workers that were abandoned and have not returned yet.</summary>
    public int AbandonedWorkers => Volatile.Read(ref _abandoned);

    /// <summary>
    /// How long the current worker has been running its present call; <c>null</c> while it is idle. A long value means
    /// the target is slow or hung (the worker pool fails fast for optional calls then).
    /// </summary>
    public TimeSpan? CurrentCallDuration
    {
        get
        {
            Worker current;
            lock (_gate)
            {
                current = _current;
            }

            var since = Volatile.Read(ref current.RunningSince);
            return since == 0 ? null : TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - since));
        }
    }

    /// <summary>
    /// The context of the current worker once its thread created it (<c>null</c> before, or if creating it failed). Read only
    /// thread-safe members of it from other threads (e.g. a reference count for <see cref="WorkerPool{TContext}"/>'s keep-alive).
    /// </summary>
    public TContext? CurrentContext
    {
        get
        {
            Worker current;
            lock (_gate)
            {
                current = _current;
            }

            return current.Context is TContext context ? context : default;
        }
    }

    /// <summary>Raised when a worker is abandoned (for logging).</summary>
    public event Action<string>? WorkerAbandoned;

    public async Task<T> InvokeAsync<T>(Func<TContext, T> work, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();

        var item = new WorkItem<T>(work);
        Worker worker;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_abandoned >= _options.MaxAbandonedWorkers)
            {
                throw new TimeoutException($"UI Automation is unresponsive ({_abandoned} worker(s) stuck in calls).");
            }

            worker = _current;
            worker.Post(item);
        }

        try
        {
            return await item.Completion.WaitAsync(timeout ?? _options.DefaultTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!item.Completion.IsFaulted)
        {
            // Only the wait timed out; a TimeoutException the work threw itself (e.g. "session busy") propagates unchanged.
            if (item.TryClaim())
            {
                // Never started (queued behind something slow): drop it. If the call it waited for is itself over the
                // watchdog budget (e.g. its caller cancelled instead of timing out), that worker is presumed stuck.
                var since = Volatile.Read(ref worker.RunningSince);
                if (since != 0 && Environment.TickCount64 - since > (long)_options.DefaultTimeout.TotalMilliseconds)
                {
                    Abandon(worker);
                }

                throw new TimeoutException("UI Automation call timed out while queued.");
            }

            if (!item.Completion.IsCompleted)
            {
                // Running on the worker and over its budget: the worker is presumed stuck.
                Abandon(worker);
            }

            throw new TimeoutException("UI Automation call timed out.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            item.TryClaim(); // if not yet started, it will never run
            throw;
        }
    }

    public Task InvokeAsync(Action<TContext> work, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return InvokeAsync(ctx =>
        {
            work(ctx);
            return true;
        }, timeout, cancellationToken);
    }

    public void Dispose() => Dispose(TimeSpan.FromSeconds(2));

    /// <summary>
    /// Waits until the current worker thread and every abandoned worker thread have ended (after <see cref="Dispose(TimeSpan)"/>),
    /// all within <paramref name="timeout"/>. An abandoned worker returns once its target answers or dies (a test that ends a hung app
    /// before disposing); joining it lets it release its UI Automation instance on its own thread instead of being killed inside a call
    /// at process exit (S31 hardening of the exit spin, ARCHITECTURE §9 "Offen nach S8" (2)).
    /// </summary>
    /// <returns><c>false</c> if one of them is still running after <paramref name="timeout"/>.</returns>
    public bool WaitForExit(TimeSpan timeout)
    {
        Thread[] threads;
        lock (_gate)
        {
            _abandonedThreads.RemoveAll(t => !t.IsAlive);
            threads = [_current.Thread, .. _abandonedThreads];
        }

        var deadline = Stopwatch.StartNew();
        var all = true;
        foreach (var thread in threads)
        {
            var left = timeout - deadline.Elapsed;
            all &= thread.Join(left < TimeSpan.Zero ? TimeSpan.Zero : left);
        }

        return all;
    }

    /// <summary>Stops the current worker; waits at most <paramref name="join"/> for its thread (zero = do not wait).</summary>
    public void Dispose(TimeSpan join)
    {
        Worker current;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            current = _current;
        }

        current.Complete();
        if (join > TimeSpan.Zero)
        {
            current.Thread.Join(join);
        }
    }

    /// <summary>
    /// Hands the lane to a fresh worker if the current one runs on <paramref name="thread"/>: an action whose dispatching call did not
    /// return in time (modal dialog, S21b) keeps its thread, the lane goes on (queued work moves over). Counts as an abandoned
    /// worker until the call returns; the old worker then ends and disposes its context on its own thread.
    /// </summary>
    public void AbandonWorkerOn(Thread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Worker current;
        lock (_gate)
        {
            current = _current;
        }

        if (current.Thread == thread)
        {
            Abandon(current, "an action's call did not return");
        }
    }

    private void Abandon(Worker worker, string reason = "call exceeded its timeout")
    {
        lock (_gate)
        {
            if (worker.Abandoned || _disposed)
            {
                return;
            }

            worker.Abandoned = true;
            _abandoned++;
            _abandonedThreads.RemoveAll(t => !t.IsAlive);
            _abandonedThreads.Add(worker.Thread);
            _current = StartWorker();

            // Move everything still queued on the stuck worker to the new one.
            while (worker.Queue.Reader.TryRead(out var pending))
            {
                _current.Post(pending);
            }

            worker.Complete();
        }

        Trace.TraceWarning($"{_threadName}: worker '{worker.Thread.Name}' abandoned ({reason}).");
        WorkerAbandoned?.Invoke(worker.Thread.Name ?? _threadName);
    }

    private Worker StartWorker()
    {
        var worker = new Worker(Channel.CreateUnbounded<IWorkItem>(new UnboundedChannelOptions { SingleReader = false }), _apartment == ApartmentState.STA);
        var thread = new Thread(() => RunWorker(worker))
        {
            IsBackground = true,
            Name = $"{_threadName}#{Interlocked.Increment(ref _generation)}",
        };
        thread.SetApartmentState(_apartment);
        worker.Thread = thread;
        thread.Start();
        return worker;
    }

    private void RunWorker(Worker worker)
    {
        TContext? context = default;
        Exception? contextError = null;
        try
        {
            context = _contextFactory();
            worker.Context = context;
        }
        catch (Exception ex)
        {
            contextError = ex;
        }

        try
        {
            var reader = worker.Queue.Reader;
            if (worker.Signal is { } signal)
            {
                // STA: drain the queue, then sleep until new work arrives or a window message has to be dispatched.
                while (!worker.Abandoned)
                {
                    RunQueued(worker, context, contextError);
                    if (worker.Abandoned || reader.Completion.IsCompleted)
                    {
                        break;
                    }

                    WaitPumping(signal);
                }
            }
            else
            {
                while (!worker.Abandoned && reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                {
                    RunQueued(worker, context, contextError);
                }
            }
        }
        finally
        {
            try
            {
                context?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{_threadName}: disposing worker context failed: {ex.Message}");
            }

            worker.Context = null;
            worker.DisposeSignal();
            if (worker.Abandoned)
            {
                Interlocked.Decrement(ref _abandoned);
            }
        }
    }

    private static void RunQueued(Worker worker, TContext? context, Exception? contextError)
    {
        while (!worker.Abandoned && worker.Queue.Reader.TryRead(out var item))
        {
            if (!item.TryClaim())
            {
                continue; // timed out or cancelled before it started
            }

            if (contextError is not null)
            {
                item.Fail(contextError);
                continue;
            }

            Volatile.Write(ref worker.RunningSince, Math.Max(1, Environment.TickCount64));
            try
            {
                item.Run(context!);
            }
            finally
            {
                Volatile.Write(ref worker.RunningSince, 0);
            }
        }
    }

    /// <summary>Waits for the work signal and dispatches every window message that arrives meanwhile (STA workers).</summary>
    private static unsafe void WaitPumping(AutoResetEvent signal)
    {
        var handle = (HANDLE)signal.SafeWaitHandle.DangerousGetHandle();
        var result = PInvoke.MsgWaitForMultipleObjectsEx(
            new ReadOnlySpan<HANDLE>(&handle, 1), PInvoke.INFINITE, QUEUE_STATUS_FLAGS.QS_ALLINPUT, MSG_WAIT_FOR_MULTIPLE_OBJECTS_EX_FLAGS.MWMO_INPUTAVAILABLE);
        if (result == WAIT_EVENT.WAIT_FAILED)
        {
            Thread.Sleep(1); // never spin
        }

        while (PInvoke.PeekMessage(out var msg, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE))
        {
            if (msg.message == PInvoke.WM_QUIT)
            {
                continue; // the worker's lifetime is its queue, not WM_QUIT
            }

            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }
    }

    private interface IWorkItem
    {
        bool TryClaim();

        void Run(TContext context);

        void Fail(Exception exception);
    }

    private sealed class WorkItem<T>(Func<TContext, T> work) : IWorkItem
    {
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _claimed;

        public Task<T> Completion => _tcs.Task;

        public bool TryClaim() => Interlocked.Exchange(ref _claimed, 1) == 0;

        public void Run(TContext context)
        {
            try
            {
                _tcs.TrySetResult(work(context));
            }
            catch (Exception ex)
            {
                _tcs.TrySetException(ex);
            }
        }

        public void Fail(Exception exception) => _tcs.TrySetException(exception);
    }

    private sealed class Worker(Channel<IWorkItem> queue, bool pumps)
    {
        private readonly Lock _signalGate = new();

        public Channel<IWorkItem> Queue { get; } = queue;

        /// <summary>STA workers only: set whenever work is queued or the queue completes (they wait on it while pumping).</summary>
        public AutoResetEvent? Signal { get; private set; } = pumps ? new AutoResetEvent(false) : null;

        public Thread Thread { get; set; } = null!;

        public volatile bool Abandoned;

        /// <summary>The context once the worker thread created it.</summary>
        public volatile object? Context;

        public void Post(IWorkItem item)
        {
            Queue.Writer.TryWrite(item);
            Wake();
        }

        public void Complete()
        {
            Queue.Writer.TryComplete();
            Wake();
        }

        public void DisposeSignal()
        {
            lock (_signalGate)
            {
                Signal?.Dispose();
                Signal = null;
            }
        }

        private void Wake()
        {
            lock (_signalGate)
            {
                Signal?.Set();
            }
        }

        /// <summary><see cref="Environment.TickCount64"/> when the running call started; 0 = idle.</summary>
        public long RunningSince;
    }
}
