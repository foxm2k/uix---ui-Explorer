using System.Collections.Concurrent;
using System.Globalization;
using Uix.Platform.Windows;

namespace Uix.Driver.Java.Jab;

/// <summary>
/// Thread model of the Java Access Bridge (SPEC-PHASE3 §8, probe ARCHITECTURE §14.3, CLAUDE.md invariant 3):
/// <list type="bullet">
/// <item><b>Pump thread:</b> its own <see cref="Win32UiThread"/> (never the overlay/hook thread) runs <c>Windows_run</c> and then pumps
/// messages for the life of the bridge (the JVMs talk to the bridge's hidden window).</item>
/// <item><b>Call thread:</b> exactly one thread makes every other call (<see cref="JabSession"/>), one job at a time; it also releases
/// references (maintenance passes between jobs), so a release never runs while a job uses the reference.</item>
/// <item><b>Watchdog:</b> a native call that runs longer than <see cref="JavaOptions.CallBudget"/> (1 s) marks the bridge as busy: the
/// waiting jobs fail with <see cref="TimeoutException"/> ("Java Access Bridge busy: … does not respond") and new jobs fail at once until
/// the call returns. The DLL serializes all calls over all JVMs and has no timeout, so this is the only way to keep the daemon
/// responsive; other drivers are never affected (own threads).</item>
/// </list>
/// </summary>
internal sealed class JabBridge : IDisposable
{
    private readonly IJabApi _api;
    private readonly JavaOptions _options;
    private readonly JavaDiagnostics _diagnostics;
    private readonly Action<JabSession, bool> _maintenance;
    private readonly BlockingCollection<JabJob> _queue = new(new ConcurrentQueue<JabJob>());
    private readonly ConcurrentDictionary<JabJob, byte> _pending = new();
    private readonly Lock _busyGate = new();
    private readonly Thread _callThread;
    private readonly Timer _watchdog;
    private readonly Win32UiThread _pump;
    private long _nativeStartedAt;
    private string _nativeTarget = "";
    private string? _busy;
    private int _disposed;

    private JabBridge(IJabApi api, JavaOptions options, JavaDiagnostics diagnostics, Action<JabSession, bool> maintenance, Win32UiThread pump)
    {
        _api = api;
        _options = options;
        _diagnostics = diagnostics;
        _maintenance = maintenance;
        _pump = pump;
        StartedAt = Environment.TickCount64;
        _callThread = new Thread(CallLoop) { IsBackground = true, Name = "Uix.JabCalls" };
        _callThread.Start();
        var period = TimeSpan.FromMilliseconds(Math.Clamp(options.CallBudget.TotalMilliseconds / 10, 10, 100));
        _watchdog = new Timer(_ => CheckWatchdog(), null, period, period);
    }

    /// <summary>Busy, recovered, …: for the daemon log.</summary>
    public event Action<string>? Log;

    public IJabApi Api => _api;

    /// <summary><see cref="Environment.TickCount64"/> when <c>Windows_run</c> returned (the handshake with running JVMs follows).</summary>
    public long StartedAt { get; }

    public int CallThreadId => _callThread.ManagedThreadId;

    /// <summary>Whether <see cref="Dispose"/> ran (tests).</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public int PumpThreadId { get; private set; }

    /// <summary>Why the bridge is busy right now, or <c>null</c>.</summary>
    public string? Busy
    {
        get
        {
            lock (_busyGate)
            {
                return _busy;
            }
        }
    }

    /// <summary>Starts the pump thread, runs <c>Windows_run</c> on it and starts the call thread and the watchdog.</summary>
    public static async Task<JabBridge> StartAsync(IJabApi api, JavaOptions options, JavaDiagnostics diagnostics, Action<JabSession, bool> maintenance)
    {
        var pump = await Win32UiThread.StartAsync("Uix.JabPump").ConfigureAwait(false);
        try
        {
            var pumpThread = await pump.InvokeAsync(() =>
            {
                api.Run();
                return Environment.CurrentManagedThreadId;
            }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return new JabBridge(api, options, diagnostics, maintenance, pump) { PumpThreadId = pumpThread };
        }
        catch
        {
            pump.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the call thread. <paramref name="target"/> names what the job talks to (for the busy message).
    /// Fails with <see cref="TimeoutException"/> if the bridge is busy, becomes busy meanwhile or the job takes longer than
    /// <paramref name="timeout"/>; the job then stops at its next native call and its references are released.
    /// </summary>
    public async Task<T> InvokeAsync<T>(string target, Func<JabSession, T> work, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Busy is { } busy)
        {
            throw new TimeoutException(busy);
        }

        var job = new JabJob<T>(target, work);
        _pending[job] = 0;
        try
        {
            _queue.Add(job, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            _pending.TryRemove(job, out _);
            throw new ObjectDisposedException(nameof(JabBridge));
        }

        if (Busy is { } late)
        {
            job.Abandon(new TimeoutException(late)); // the watchdog fired between the check above and the queueing
        }

        try
        {
            return await job.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!job.Task.IsCompleted)
        {
            var ex = new TimeoutException(
                $"Java Access Bridge: the call for {target} did not finish within {timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s.");
            job.Abandon(ex);
            throw ex;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !job.Task.IsCompleted)
        {
            job.Abandon(new OperationCanceledException(cancellationToken));
            throw;
        }
    }

    /// <summary>One native call on the call thread, watched by the watchdog.</summary>
    internal T Native<T>(string target, Func<T> call)
    {
        if (Environment.CurrentManagedThreadId != _callThread.ManagedThreadId)
        {
            _diagnostics.WrongThread();
            throw new InvalidOperationException("Java Access Bridge calls must run on the bridge's call thread.");
        }

        Volatile.Write(ref _nativeTarget, target);
        Volatile.Write(ref _nativeStartedAt, Math.Max(1, Environment.TickCount64));
        try
        {
            return call();
        }
        finally
        {
            string? recovered;
            lock (_busyGate)
            {
                Volatile.Write(ref _nativeStartedAt, 0);
                recovered = _busy;
                _busy = null;
            }

            if (recovered is not null)
            {
                Log?.Invoke($"Java Access Bridge responds again (was: {recovered})");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.CompleteAdding();
        foreach (var job in _pending.Keys)
        {
            if (job.TryStart())
            {
                job.Fail(new ObjectDisposedException(nameof(JabBridge))); // never ran: nothing to release
                _pending.TryRemove(job, out _);
            }
        }

        // The call thread runs the final maintenance pass (releases every reference) and ends; a call stuck in a hung JVM keeps it.
        var ended = Environment.CurrentManagedThreadId == _callThread.ManagedThreadId || _callThread.Join(TimeSpan.FromSeconds(2));
        _watchdog.Dispose();
        if (ended)
        {
            _pump.Dispose(); // only once nothing uses the bridge any more
        }
    }

    private void CallLoop()
    {
        while (true)
        {
            JabJob? job;
            try
            {
                if (!_queue.TryTake(out job, _options.MaintenanceInterval))
                {
                    job = null;
                }
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            Maintain(final: false);
            if (job is not null)
            {
                Execute(job);
            }
            else if (_queue.IsCompleted)
            {
                break;
            }
        }

        Maintain(final: true);
    }

    private void Execute(JabJob job)
    {
        try
        {
            if (!job.TryStart())
            {
                return; // abandoned while queued
            }

            var session = new JabSession(this, _api, _diagnostics, job);
            try
            {
                job.Run(session);
            }
            catch (JabAbandonedException)
            {
                // the caller is gone (timeout, busy, cancelled); its task already failed
            }
            catch (Exception ex)
            {
                job.Fail(ex);
            }
            finally
            {
                session.Dispose(); // releases every reference the job still holds (exceptions included)
            }
        }
        finally
        {
            _pending.TryRemove(job, out _);
        }
    }

    private void Maintain(bool final)
    {
        var session = new JabSession(this, _api, _diagnostics, job: null);
        try
        {
            _maintenance(session, final);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Java Access Bridge maintenance failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            session.Dispose();
        }
    }

    private void CheckWatchdog()
    {
        List<JabJob>? fail = null;
        string? message = null;
        lock (_busyGate)
        {
            var started = Volatile.Read(ref _nativeStartedAt);
            if (_busy is not null || started == 0 || Environment.TickCount64 - started < _options.CallBudget.TotalMilliseconds)
            {
                return;
            }

            message = $"Java Access Bridge busy: {Volatile.Read(ref _nativeTarget)} does not respond (its event dispatch thread is blocked); " +
                "Java calls fail until it answers again.";
            _busy = message;
            fail = [.. _pending.Keys];
        }

        _diagnostics.BecameBusy();
        Log?.Invoke(message);
        foreach (var job in fail)
        {
            job.Abandon(new TimeoutException(message));
        }
    }
}

/// <summary>A unit of work on the call thread.</summary>
internal abstract class JabJob(string target)
{
    private int _state;
    private volatile bool _abandoned;

    public string Target { get; } = target;

    public bool IsAbandoned => _abandoned;

    /// <summary>Queued → running; <c>false</c> if it was abandoned or already started.</summary>
    public bool TryStart() => !_abandoned && Interlocked.CompareExchange(ref _state, 1, 0) == 0;

    /// <summary>The caller gives up: its task fails now, the job stops at its next native call.</summary>
    public void Abandon(Exception reason)
    {
        _abandoned = true;
        Fail(reason);
    }

    public abstract void Run(JabSession session);

    public abstract void Fail(Exception exception);
}

internal sealed class JabJob<T>(string target, Func<JabSession, T> work) : JabJob(target)
{
    private readonly TaskCompletionSource<T> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<T> Task => _result.Task;

    public override void Run(JabSession session) => _result.TrySetResult(work(session));

    public override void Fail(Exception exception) => _result.TrySetException(exception);
}

/// <summary>Thrown inside a job whose caller gave up; ends the job (its references are released).</summary>
internal sealed class JabAbandonedException() : Exception("The Java Access Bridge job was abandoned.");
