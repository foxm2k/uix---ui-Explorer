using System.Diagnostics;
using System.Threading.Channels;

namespace Uix.Driver.Uia;

/// <summary>Options for <see cref="WorkerDispatcher{TContext}"/>.</summary>
/// <param name="DefaultTimeout">Timeout for a call when the caller passes none.</param>
/// <param name="MaxAbandonedWorkers">How many hung workers may exist before calls fail fast.</param>
public sealed record WorkerDispatcherOptions(TimeSpan DefaultTimeout, int MaxAbandonedWorkers = 3);

/// <summary>
/// Serialises all work onto one dedicated thread that owns a <typeparamref name="TContext"/> (e.g. the UIA automation object).
/// Watchdog: if a running call exceeds its timeout the worker is abandoned (it may be stuck in a hung target app),
/// queued work moves to a fresh worker, and the caller gets a <see cref="TimeoutException"/> (ARCHITECTURE §6).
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
            worker.Queue.Writer.TryWrite(item);
        }

        try
        {
            return await item.Completion.WaitAsync(timeout ?? _options.DefaultTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            if (item.TryClaim())
            {
                // Never started (queued behind something slow): drop it.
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

    public void Dispose()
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

        current.Queue.Writer.TryComplete();
        current.Thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Abandon(Worker worker)
    {
        lock (_gate)
        {
            if (worker.Abandoned || _disposed)
            {
                return;
            }

            worker.Abandoned = true;
            _abandoned++;
            _current = StartWorker();

            // Move everything still queued on the stuck worker to the new one.
            while (worker.Queue.Reader.TryRead(out var pending))
            {
                _current.Queue.Writer.TryWrite(pending);
            }

            worker.Queue.Writer.TryComplete();
        }

        Trace.TraceWarning($"{_threadName}: worker '{worker.Thread.Name}' abandoned (call exceeded its timeout).");
        WorkerAbandoned?.Invoke(worker.Thread.Name ?? _threadName);
    }

    private Worker StartWorker()
    {
        var worker = new Worker(Channel.CreateUnbounded<IWorkItem>(new UnboundedChannelOptions { SingleReader = false }));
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
        }
        catch (Exception ex)
        {
            contextError = ex;
        }

        try
        {
            var reader = worker.Queue.Reader;
            while (!worker.Abandoned && reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (!worker.Abandoned && reader.TryRead(out var item))
                {
                    if (!item.TryClaim())
                    {
                        continue; // timed out or cancelled before it started
                    }

                    if (contextError is not null)
                    {
                        item.Fail(contextError);
                    }
                    else
                    {
                        item.Run(context!);
                    }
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

            if (worker.Abandoned)
            {
                Interlocked.Decrement(ref _abandoned);
            }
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

    private sealed class Worker(Channel<IWorkItem> queue)
    {
        public Channel<IWorkItem> Queue { get; } = queue;

        public Thread Thread { get; set; } = null!;

        public volatile bool Abandoned;
    }
}
