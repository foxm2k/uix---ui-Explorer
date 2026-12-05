using System.Collections.Concurrent;

namespace Uix.Driver.Ocr;

/// <summary>
/// The one OCR worker (ARCHITECTURE §6.4, SPEC-PHASE5 §4.4): a dedicated thread (a WinRT MTA thread for the real engine) that runs one
/// job at a time, never the UI thread, a hook callback or an RPC handler. Started on first use. A caller waits at most its time limit
/// (→ <see cref="TimeoutException"/>); a job that is still running then is asked to stop (its token), and while it runs over its limit
/// new jobs fail fast instead of queueing behind it.
/// </summary>
public sealed class OcrWorker : IDisposable
{
    private readonly BlockingCollection<Job> _queue = new();
    private readonly Action _initialize;
    private readonly Action _uninitialize;
    private readonly string _name;
    private readonly object _gate = new();
    private Thread? _thread;
    private Exception? _initializeError;
    private long _runningSince;
    private long _runningLimit;
    private int _disposed;

    public OcrWorker(Action? initialize = null, Action? uninitialize = null, string name = "Uix.Ocr")
    {
        _initialize = initialize ?? (() => { });
        _uninitialize = uninitialize ?? (() => { });
        _name = name;
    }

    /// <summary>The worker thread runs (it is started by the first job).</summary>
    public bool IsStarted => Volatile.Read(ref _thread) is not null;

    /// <summary>Jobs run so far (tests).</summary>
    public int Runs { get; private set; }

    /// <summary>Whether the worker runs on the calling thread (code that must stay on the worker checks it).</summary>
    public bool IsCurrentThread => Thread.CurrentThread == Volatile.Read(ref _thread);

    /// <summary>A job is running longer than its limit (the worker is stuck in the engine).</summary>
    public bool IsOverdue
    {
        get
        {
            var since = Interlocked.Read(ref _runningSince);
            return since != 0 && Environment.TickCount64 - since > Interlocked.Read(ref _runningLimit);
        }
    }

    /// <summary>Runs <paramref name="work"/> on the worker within <paramref name="timeout"/>.</summary>
    /// <exception cref="TimeoutException">Not done in time, or the worker is stuck in an earlier job.</exception>
    public async Task<T> RunAsync<T>(Func<CancellationToken, T> work, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsOverdue)
        {
            throw new TimeoutException("The OCR worker is still busy with a recognition that did not finish in time; try again later.");
        }

        EnsureStarted();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var job = new Job<T>(work, limit.Token, (long)timeout.TotalMilliseconds);
        try
        {
            _queue.Add(job, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            throw new ObjectDisposedException(nameof(OcrWorker));
        }

        try
        {
            return await job.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The OCR recognition did not finish within {timeout.TotalSeconds:0.#} s.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.CompleteAdding();
        var thread = Volatile.Read(ref _thread);
        if (thread is not null && !thread.Join(TimeSpan.FromSeconds(2)))
        {
            return; // stuck in the engine: a background thread, it ends with the process
        }

        _queue.Dispose();
    }

    private void EnsureStarted()
    {
        if (Volatile.Read(ref _thread) is not null)
        {
            return;
        }

        lock (_gate)
        {
            if (_thread is null)
            {
                var thread = new Thread(Loop) { IsBackground = true, Name = _name };
                thread.Start();
                Volatile.Write(ref _thread, thread);
            }
        }
    }

    private void Loop()
    {
        try
        {
            _initialize();
        }
        catch (Exception ex)
        {
            _initializeError = ex;
        }

        try
        {
            foreach (var job in _queue.GetConsumingEnumerable())
            {
                if (job.Token.IsCancellationRequested)
                {
                    job.Cancel();
                    continue;
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    job.Fail(new ObjectDisposedException(nameof(OcrWorker))); // queued before the shutdown: not run any more
                    continue;
                }

                if (_initializeError is { } error)
                {
                    job.Fail(new OcrUnavailableException($"The OCR worker could not start: {error.Message}", error));
                    continue;
                }

                Interlocked.Exchange(ref _runningLimit, job.LimitMs);
                Interlocked.Exchange(ref _runningSince, Environment.TickCount64);
                try
                {
                    Runs++;
                    job.Run();
                }
                finally
                {
                    Interlocked.Exchange(ref _runningSince, 0);
                }
            }
        }
        finally
        {
            if (_initializeError is null)
            {
                try
                {
                    _uninitialize();
                }
                catch (Exception)
                {
                    // ending anyway
                }
            }
        }
    }

    private abstract class Job(CancellationToken token, long limitMs)
    {
        public CancellationToken Token { get; } = token;

        public long LimitMs { get; } = limitMs;

        public abstract void Run();

        public abstract void Cancel();

        public abstract void Fail(Exception error);
    }

    private sealed class Job<T>(Func<CancellationToken, T> work, CancellationToken token, long limitMs) : Job(token, limitMs)
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        public override void Run()
        {
            try
            {
                _completion.TrySetResult(work(Token));
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested)
            {
                _completion.TrySetCanceled(Token);
            }
            catch (Exception ex)
            {
                _completion.TrySetException(ex);
            }
        }

        public override void Cancel() => _completion.TrySetCanceled(Token);

        public override void Fail(Exception error) => _completion.TrySetException(error);
    }
}
