using System.Diagnostics;

namespace Uix.Platform.Windows.Threading;

/// <summary>Where a UIA call runs: the desktop lane or the lane of one target process.</summary>
public readonly record struct WorkerLane
{
    private WorkerLane(int processId) => ProcessId = processId;

    /// <summary>Desktop-level calls (root, desktop children, hit tests without a known process).</summary>
    public static WorkerLane Desktop { get; } = new(0);

    /// <summary>Target process id; 0 = <see cref="Desktop"/>.</summary>
    public int ProcessId { get; }

    public bool IsDesktop => ProcessId <= 0;

    /// <summary>The lane of a process; unknown processes (pid ≤ 0) run on the desktop lane.</summary>
    public static WorkerLane ForProcess(int processId) => processId <= 0 ? Desktop : new WorkerLane(processId);

    public override string ToString() => IsDesktop ? "desktop" : $"p{ProcessId}";
}

/// <param name="Dispatcher">Watchdog settings of every lane (timeouts, stuck workers per lane).</param>
/// <param name="MaxProcessLanes">Upper bound of process lanes; beyond it idle lanes are evicted, else work shares one overflow lane.</param>
/// <param name="IdleTimeout">A process lane without calls for this long is closed (thread and UIA instance released).</param>
/// <param name="CleanupInterval">How often idle lanes are looked for; <c>null</c> = only via <see cref="WorkerPool{TContext}.CleanupIdle()"/>.</param>
/// <param name="BusyThreshold">A lane whose current call runs longer is considered unresponsive for optional calls.</param>
/// <param name="Apartment">
/// COM apartment of every lane thread: MTA for UIA, STA with a message pump for MSAA (S16; COM objects are bound to their STA).
/// </param>
/// <param name="LazyDesktopLane">
/// <c>false</c> (UIA, unchanged since S8): the desktop lane and its context start with the pool, so the first desktop call (root,
/// hit test of the picker) finds a ready UIA instance. <c>true</c> (MSAA): the desktop lane starts with the first desktop call;
/// most MSAA work runs on process lanes.
/// </param>
public sealed record WorkerPoolOptions(
    WorkerDispatcherOptions Dispatcher,
    int MaxProcessLanes = 16,
    TimeSpan? IdleTimeout = null,
    TimeSpan? CleanupInterval = null,
    TimeSpan? BusyThreshold = null,
    ApartmentState Apartment = ApartmentState.MTA,
    bool LazyDesktopLane = false)
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan DefaultBusyThreshold = TimeSpan.FromSeconds(3);

    public TimeSpan EffectiveIdleTimeout => IdleTimeout ?? DefaultIdleTimeout;

    public TimeSpan EffectiveBusyThreshold => BusyThreshold ?? DefaultBusyThreshold;
}

/// <summary>
/// Isolated workers (ARCHITECTURE §6, §6.4, CLAUDE.md invariant 3): one lane for desktop-level calls (with the pool, or on first use
/// with <see cref="WorkerPoolOptions.LazyDesktopLane"/>) and one
/// lane per target process, each a <see cref="WorkerDispatcher{TContext}"/> with its own thread, context (UIA instance, MSAA
/// apartment) and watchdog. UIA uses MTA lanes; MSAA (S16) uses its own pool with STA lanes that pump messages.
/// A hung application therefore only blocks the calls that go to its own process. Bounds: at most
/// <see cref="WorkerPoolOptions.MaxProcessLanes"/> process lanes plus the desktop lane and one shared overflow lane
/// (used only while every process lane is busy), each with at most <see cref="WorkerDispatcherOptions.MaxAbandonedWorkers"/>
/// stuck threads. Lanes without calls for <see cref="WorkerPoolOptions.IdleTimeout"/> are closed; lanes with work in
/// flight, stuck workers, or a context that must be kept alive (<c>keepAlive</c>, e.g. MSAA objects still referenced by the
/// element registry) are never closed or evicted.
/// </summary>
public sealed class WorkerPool<TContext> : IDisposable
    where TContext : IDisposable
{
    /// <summary>Shared deadline of <see cref="Dispose"/> for all lane threads.</summary>
    public static readonly TimeSpan ShutdownJoin = TimeSpan.FromSeconds(2);

    private readonly Func<TContext> _contextFactory;
    private readonly string _threadName;
    private readonly WorkerPoolOptions _options;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Lane> _lanes = [];
    private readonly Func<TContext, bool>? _keepAlive;
    private readonly Timer? _cleanup;
    private Lane? _desktop;
    private Lane? _overflow;
    private bool _disposed;

    /// <param name="keepAlive">
    /// Optional: a lane whose current context answers <c>true</c> is never closed as idle nor evicted (S16: STA lanes whose COM
    /// objects are still referenced). Called under the pool's lock; must be cheap and thread-safe.
    /// </param>
    public WorkerPool(Func<TContext> contextFactory, string threadName, WorkerPoolOptions options, Func<TContext, bool>? keepAlive = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _threadName = threadName;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _keepAlive = keepAlive;
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxProcessLanes, 1, nameof(options));
        if (!options.LazyDesktopLane)
        {
            _desktop = CreateLane("desktop");
        }

        if (options.CleanupInterval is { } interval && interval > TimeSpan.Zero)
        {
            _cleanup = new Timer(_ => CleanupIdle(), null, interval, interval);
        }
    }

    /// <summary>Raised with the worker's thread name when a stuck worker is abandoned (for logging).</summary>
    public event Action<string>? WorkerAbandoned;

    /// <summary>Raised with the lane name when an idle lane is closed (for logging/tests).</summary>
    public event Action<string>? LaneClosed;

    /// <summary>Stuck workers over all lanes that have not returned yet.</summary>
    public int AbandonedWorkers
    {
        get
        {
            lock (_gate)
            {
                return AllLanes().Sum(l => l.Dispatcher.AbandonedWorkers);
            }
        }
    }

    /// <summary>Number of open process lanes (without desktop and overflow).</summary>
    public int ProcessLaneCount
    {
        get
        {
            lock (_gate)
            {
                return _lanes.Count;
            }
        }
    }

    /// <summary>Whether the overflow lane was needed (all process lanes busy at the cap).</summary>
    public bool OverflowInUse
    {
        get
        {
            lock (_gate)
            {
                return _overflow is not null;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the lane's worker.
    /// </summary>
    /// <param name="failFastIfBusy">
    /// For optional work (e.g. one window of a desktop-wide search): if the lane currently has a stuck worker or a call
    /// running longer than <see cref="WorkerPoolOptions.BusyThreshold"/>, throw <see cref="TimeoutException"/> right away
    /// instead of queueing behind it.
    /// </param>
    public async Task<T> InvokeAsync<T>(
        WorkerLane lane, Func<TContext, T> work, TimeSpan? timeout = null, CancellationToken cancellationToken = default, bool failFastIfBusy = false,
        bool existingLaneOnly = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        var target = Acquire(lane, existingLaneOnly) ??
            throw new InvalidOperationException($"No open lane for {lane} (existingLaneOnly).");
        try
        {
            if (failFastIfBusy && IsUnresponsive(target))
            {
                throw new TimeoutException($"The target ({target.Name}) is not responding (a previous call is still stuck); skipped.");
            }

            return await target.Dispatcher.InvokeAsync(work, timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release(target);
        }
    }

    /// <summary>
    /// Runs an action on the lane's worker (S21b: MSAA actions on the STA that owns the element's references), in the phases of
    /// <see cref="ActionWorkers"/>: until <see cref="DispatchGate.Begin"/> the work only prepares (a timeout or cancellation then
    /// dispatches nothing); a dispatching call that does not return within <paramref name="returnDeadline"/> yields
    /// <c>Dispatched = true</c>, and the lane gets a fresh worker so that other calls to the process go on (the old worker stays in
    /// the call, counts as stuck and ends after it returned).
    /// </summary>
    /// <exception cref="TimeoutException">Not ready in time (nothing dispatched) or the lane has too many stuck workers.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the dispatch (nothing dispatched).</exception>
    public async Task<ActionWorkerOutcome<T>> InvokeActionAsync<T>(
        WorkerLane lane, Func<TContext, DispatchGate, T> work, TimeSpan prepareTimeout, TimeSpan returnDeadline, TimeSpan verifyDeadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        var target = Acquire(lane, existingOnly: false)!;
        try
        {
            var gate = new DispatchGate();
            Thread? thread = null;

            // The watchdog budget covers all three phases; the phases below decide earlier, so it only cleans up.
            var done = target.Dispatcher.InvokeAsync(
                ctx =>
                {
                    Volatile.Write(ref thread, Thread.CurrentThread);
                    try
                    {
                        return work(ctx, gate);
                    }
                    finally
                    {
                        gate.End();
                    }
                },
                prepareTimeout + returnDeadline + verifyDeadline,
                CancellationToken.None);
            return await ActionPhases.AwaitAsync(
                gate, done, prepareTimeout, returnDeadline, verifyDeadline,
                onLateReturn: () =>
                {
                    if (Volatile.Read(ref thread) is { } stuck)
                    {
                        target.Dispatcher.AbandonWorkerOn(stuck);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Release(target);
        }
    }

    /// <summary>Whether optional work on this lane would be skipped right now (see <c>failFastIfBusy</c>).</summary>
    public bool IsUnresponsive(WorkerLane lane)
    {
        lock (_gate)
        {
            var target = lane.IsDesktop ? _desktop : _lanes.GetValueOrDefault(lane.ProcessId);
            return target is not null && IsUnresponsive(target);
        }
    }

    /// <summary>Whether a process lane is open (for tests and diagnostics).</summary>
    public bool HasLane(WorkerLane lane)
    {
        lock (_gate)
        {
            return lane.IsDesktop ? _desktop is not null : _lanes.ContainsKey(lane.ProcessId);
        }
    }

    /// <summary>Closes process lanes that have been idle for <see cref="WorkerPoolOptions.IdleTimeout"/> (also run by the timer).</summary>
    public int CleanupIdle() => CleanupIdle(_options.EffectiveIdleTimeout);

    /// <summary>Closes process lanes (and the overflow lane) without work in flight that have been idle for <paramref name="idleFor"/>.</summary>
    /// <returns>Number of closed lanes.</returns>
    public int CleanupIdle(TimeSpan idleFor)
    {
        List<Lane> closed = [];
        lock (_gate)
        {
            if (_disposed)
            {
                return 0;
            }

            var now = Environment.TickCount64;
            foreach (var (pid, lane) in _lanes.ToArray())
            {
                if (IsIdle(lane) && now - lane.LastUsed >= (long)idleFor.TotalMilliseconds)
                {
                    _lanes.Remove(pid);
                    closed.Add(lane);
                }
            }

            if (_overflow is { } overflow && IsIdle(overflow) && now - overflow.LastUsed >= (long)idleFor.TotalMilliseconds)
            {
                _overflow = null;
                closed.Add(overflow);
            }
        }

        foreach (var lane in closed)
        {
            Close(lane);
        }

        return closed.Count;
    }

    public void Dispose()
    {
        List<Lane> lanes;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lanes = [.. AllLanes()];
            _lanes.Clear();
            _overflow = null;
            _desktop = null;
        }

        _cleanup?.Dispose();

        // Stop all lanes at once, then give their threads one shared deadline to finish (they release their UIA instance
        // on the way out); a worker stuck in a hung application is left behind.
        foreach (var lane in lanes)
        {
            lane.Dispatcher.Dispose(TimeSpan.Zero);
        }

        var deadline = Stopwatch.StartNew();
        foreach (var lane in lanes)
        {
            lane.Dispatcher.WaitForExit(ShutdownJoin - deadline.Elapsed);
        }
    }

    /// <param name="existingOnly">Never creates (or evicts for) a lane: <c>null</c> if the lane is not open (e.g. a drain of queued work).</param>
    private Lane? Acquire(WorkerLane lane, bool existingOnly)
    {
        Lane? evicted = null;
        Lane target;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (existingOnly && !(lane.IsDesktop ? _desktop is not null : _lanes.ContainsKey(lane.ProcessId)))
            {
                return null;
            }

            if (lane.IsDesktop)
            {
                target = _desktop ??= CreateLane("desktop");
            }
            else if (!_lanes.TryGetValue(lane.ProcessId, out target!))
            {
                if (_lanes.Count >= _options.MaxProcessLanes)
                {
                    // At the cap: replace the least recently used idle lane, else share the overflow lane.
                    var victim = _lanes.Values.Where(IsIdle).OrderBy(l => l.LastUsed).FirstOrDefault();
                    if (victim is not null)
                    {
                        _lanes.Remove(victim.ProcessId);
                        evicted = victim;
                    }
                }

                if (_lanes.Count < _options.MaxProcessLanes)
                {
                    target = CreateLane(lane.ToString(), lane.ProcessId);
                    _lanes[lane.ProcessId] = target;
                }
                else
                {
                    target = _overflow ??= CreateLane("overflow");
                }
            }

            target.InFlight++;
            target.LastUsed = Environment.TickCount64;
        }

        if (evicted is not null)
        {
            Close(evicted);
        }

        return target;
    }

    private void Release(Lane lane)
    {
        lock (_gate)
        {
            lane.InFlight--;
            lane.LastUsed = Environment.TickCount64;
        }
    }

    private bool IsUnresponsive(Lane lane) =>
        lane.Dispatcher.AbandonedWorkers > 0 || lane.Dispatcher.CurrentCallDuration > _options.EffectiveBusyThreshold;

    /// <summary>Must be called under the lock.</summary>
    /// <remarks>A call still running after its caller gave up (cancelled) keeps the lane busy, so its thread is never leaked.</remarks>
    private bool IsIdle(Lane lane) =>
        lane.InFlight == 0 && lane.Dispatcher.AbandonedWorkers == 0 && lane.Dispatcher.CurrentCallDuration is null &&
        !(_keepAlive is not null && lane.Dispatcher.CurrentContext is { } context && _keepAlive(context));

    private IEnumerable<Lane> AllLanes()
    {
        if (_desktop is not null)
        {
            yield return _desktop;
        }

        if (_overflow is not null)
        {
            yield return _overflow;
        }

        foreach (var lane in _lanes.Values)
        {
            yield return lane;
        }
    }

    private Lane CreateLane(string name, int processId = 0)
    {
        var dispatcher = new WorkerDispatcher<TContext>(_contextFactory, $"{_threadName}.{name}", _options.Apartment, _options.Dispatcher);
        dispatcher.WorkerAbandoned += thread => WorkerAbandoned?.Invoke(thread);
        return new Lane(name, processId, dispatcher) { LastUsed = Environment.TickCount64 };
    }

    private void Close(Lane lane)
    {
        // The worker is idle (no work in flight), so it ends right away; do not block the caller on its thread.
        lane.Dispatcher.Dispose(TimeSpan.Zero);
        Trace.TraceInformation($"{_threadName}: lane '{lane.Name}' closed");
        LaneClosed?.Invoke(lane.Name);
    }

    private sealed class Lane(string name, int processId, WorkerDispatcher<TContext> dispatcher)
    {
        public string Name { get; } = name;

        public int ProcessId { get; } = processId;

        public WorkerDispatcher<TContext> Dispatcher { get; } = dispatcher;

        /// <summary>Calls routed to this lane that have not finished (guarded by the pool lock).</summary>
        public int InFlight { get; set; }

        public long LastUsed { get; set; }
    }
}
