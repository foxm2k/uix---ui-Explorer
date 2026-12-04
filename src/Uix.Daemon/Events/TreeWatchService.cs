using System.Threading.Channels;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Events;

/// <summary>A connection that watches elements and receives <c>tree.changed</c>.</summary>
public interface IWatchClient
{
    int Id { get; }

    Task NotifyTreeChangedAsync(TreeChangedNotification notification);
}

/// <summary>Timing and limits of <see cref="TreeWatchService"/> (SPEC-PHASE5 §3.1/§3.3; tests shorten them).</summary>
public sealed record TreeWatchOptions
{
    public static TreeWatchOptions Default { get; } = new();

    /// <summary>Events of a group are evaluated once it was quiet this long …</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>… but at the latest this long after the first pending event.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Interval of the diff for elements without events (UIA2, Win32/WinForms, foreign drivers, storm mode).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>More events than this in <see cref="StormWindow"/> per group start the storm mode (P-E1: a WPF storm gave ~370/s).</summary>
    public int StormThreshold { get; init; } = 300;

    public TimeSpan StormWindow { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a group is polled instead of evented after a storm.</summary>
    public TimeSpan StormPause { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Most elements evaluated at the same time (the rest follows in the next round).</summary>
    public int RoundBudget { get; init; } = 50;

    public int MaxPerConnection { get; init; } = ProtocolLimits.MaxWatchPerConnection;

    public int MaxPerDaemon { get; init; } = ProtocolLimits.MaxWatchPerDaemon;

    public int MaxEventWindows { get; init; } = ProtocolLimits.MaxWatchEventWindows;

    /// <summary>Budget of one driver call (subscribe, capture).</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Budget for sending one notification to a slow client.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Shared budget for removing handlers when a set is cleared or the daemon stops.</summary>
    public TimeSpan CleanupTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Changes waiting for one connection before they collapse into a single <c>resync</c> (slow or stalled client).</summary>
    public int MaxOutbox { get; init; } = 1000;

    /// <summary>Budget of the responsiveness probe of the evented targets (once per <see cref="PollInterval"/>).</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Wake-up interval of the evaluation loop while elements are watched.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(50);
}

/// <summary>
/// <c>tree.watch</c> (SPEC-PHASE5 §3, ARCHITECTURE §6.6): one watch set per connection; the watched elements are pinned in the registry.
/// Driver events (or a 1-Hz poll) only mark elements as dirty; a debouncer per group (top-level window) decides when a diff of the
/// element's summary and children runs; real differences go out as <c>tree.changed</c> to the watching connection. A token bucket per
/// group switches to polling during event storms (<c>resync</c>), and evaluation pauses while the picker runs.
/// Event callbacks only write to a channel (CLAUDE.md invariant 3); everything else runs on the evaluation loop or the RPC caller.
/// </summary>
public sealed class TreeWatchService : IAsyncDisposable
{
    private readonly IElementService _elements;
    private readonly IDaemonLog _log;
    private readonly Func<bool> _pickerActive;
    private readonly TreeWatchOptions _options;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<IWatchClient, Session> _sessions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);
    private readonly Channel<Signal> _signals = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions());
    private readonly Channel<Outcome> _outcomes = Channel.CreateUnbounded<Outcome>(new UnboundedChannelOptions());
    private readonly List<Task> _work = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Task? _loop;
    private int _total;
    private int _busy;
    private long _evaluations;
    private long _storms;
    private int _disposed;
    private volatile bool _degraded;
    private long _nextProbe;
    private Task _probe = Task.CompletedTask;

    /// <param name="pickerActive">While true, no diff runs (events are only recorded, SPEC-PHASE5 §3.3).</param>
    /// <param name="autoRun"><c>false</c> = no background loop; tests drive it with <see cref="PumpAsync"/> and a manual clock.</param>
    public TreeWatchService(
        IElementService elements, IDaemonLog? log = null, Func<bool>? pickerActive = null, TreeWatchOptions? options = null, TimeProvider? time = null,
        bool autoRun = true)
    {
        _elements = elements ?? throw new ArgumentNullException(nameof(elements));
        _log = log ?? NullLog.Instance;
        _pickerActive = pickerActive ?? (() => false);
        _options = options ?? TreeWatchOptions.Default;
        _time = time ?? TimeProvider.System;
        if (autoRun)
        {
            _loop = Task.Run(RunLoopAsync);
        }
    }

    /// <summary>Watched elements over all connections.</summary>
    public int WatchedCount
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values.Sum(s => s.Nodes.Count);
            }
        }
    }

    /// <summary>Watched elements with a live event subscription (AK-E3: 0 after unwatch/disconnect).</summary>
    public int SubscriptionCount
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Values.Sum(s => s.Nodes.Values.Count(n => n.Subscription is not null));
            }
        }
    }

    /// <summary>Diffs run so far (tests: "no evaluation while the picker runs").</summary>
    public long Evaluations => Interlocked.Read(ref _evaluations);

    /// <summary>
    /// A target with event handlers does not answer: UIA's event delivery to this process is stalled, so every evented element is polled
    /// as well until all targets answer again (S24, SPEC-PHASE5 §3.3).
    /// </summary>
    public bool EventsDegraded => _degraded;

    /// <summary>Groups (top-level windows) the service tracks (diagnostics, tests).</summary>
    internal int GroupCount
    {
        get
        {
            lock (_gate)
            {
                return _groups.Count;
            }
        }
    }

    /// <summary>Storm modes entered so far.</summary>
    public long Storms => Interlocked.Read(ref _storms);

    private long Now => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>
    /// Applies <c>tree.watch</c> for a connection: removes, switches the view, then adds. An added element is subscribed and its state
    /// captured before the call returns, so every later change is reported. Ids must be well-formed (checked by the RPC layer).
    /// </summary>
    public async Task<TreeWatchResult> WatchAsync(
        IWatchClient client, IReadOnlyList<string>? add, IReadOnlyList<string>? remove, TreeView? view, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var detached = new List<Node>();
        var recapture = new List<Node>();
        var arming = new List<Node>();
        var rejected = new List<WatchRejection>();
        Session session;
        TreeView currentView;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(client, out session!))
            {
                session = new Session(client);
                _sessions[client] = session;
            }

            foreach (var id in (remove ?? []).Distinct(StringComparer.Ordinal))
            {
                if (session.Nodes.TryGetValue(id, out var node))
                {
                    Detach(node, detached);
                }
            }

            if (view is { } newView && newView != session.View)
            {
                session.View = newView;
                recapture.AddRange(session.Nodes.Values);
            }

            currentView = session.View;
            foreach (var id in (add ?? []).Distinct(StringComparer.Ordinal))
            {
                if (session.Nodes.ContainsKey(id) || session.Arming.ContainsKey(id))
                {
                    continue;
                }

                if (session.Nodes.Count + session.Arming.Count >= _options.MaxPerConnection || _total >= _options.MaxPerDaemon)
                {
                    rejected.Add(new WatchRejection { ElementId = id, Reason = WatchRejectionReason.Limit });
                    continue;
                }

                var node = new Node(session, id) { Epoch = session.Epoch };
                session.Arming[id] = node;
                _total++;
                arming.Add(node);
            }
        }

        await CleanupAsync(detached).ConfigureAwait(false);
        using (var throttle = new SemaphoreSlim(8))
        {
            var results = await Task.WhenAll(arming.Select(async node =>
            {
                try
                {
                    await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Abandon(node); // never started: give its reservation back
                    throw;
                }

                try
                {
                    return await ArmAsync(node, currentView, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    throttle.Release();
                }
            })).ConfigureAwait(false);
            rejected.AddRange(results.OfType<WatchRejection>());
            foreach (var node in recapture)
            {
                await CaptureSilentlyAsync(node, currentView, cancellationToken).ConfigureAwait(false);
            }
        }

        _wake.Release();
        lock (_gate)
        {
            return new TreeWatchResult { Watched = session.Nodes.Count, Rejected = rejected.Count > 0 ? rejected : null };
        }
    }

    /// <summary><c>tree.unwatch</c>: empties the connection's set and removes its handlers.</summary>
    public Task UnwatchAsync(IWatchClient client) => ClearAsync(client, close: false);

    /// <summary>The connection ended (CLAUDE.md invariant 4a): empty its set, release pins and handlers.</summary>
    public Task OnClientDisconnectedAsync(IWatchClient client) => ClearAsync(client, close: true);

    /// <summary>
    /// One round of the evaluation loop: drains events, handles storms and re-subscriptions, starts due diffs and sends the results.
    /// With <paramref name="untilIdle"/> (tests) it waits for every started job and repeats until nothing is pending.
    /// </summary>
    internal async Task PumpAsync(bool untilIdle = false)
    {
        do
        {
            Round();
            if (!untilIdle)
            {
                break;
            }

            Task[] work;
            lock (_work)
            {
                work = [.. _work];
            }

            await Task.WhenAll(work).ConfigureAwait(false);
            Collect();
        }
        while (untilIdle && HasRunningWork());
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        var detached = new List<Node>();
        lock (_gate)
        {
            foreach (var session in _sessions.Values)
            {
                session.Closed = true;
                foreach (var node in session.Nodes.Values.ToArray())
                {
                    Detach(node, detached);
                }
            }

            _sessions.Clear();
        }

        await CleanupAsync(detached).ConfigureAwait(false);
        Task[] work;
        lock (_work)
        {
            work = [.. _work];
        }

        try
        {
            await Task.WhenAll(work).WaitAsync(_options.CleanupTimeout, _time).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // a diff into a hung target; its own timeout ends it
        }
    }

    private async Task RunLoopAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!HasPendingWork())
                {
                    await _wake.WaitAsync(ct).ConfigureAwait(false);
                    continue;
                }

                Round();
                await Task.Delay(_options.Tick, _time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error($"tree.watch: evaluation loop failed: {ex}");
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), _time, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private bool HasPendingWork()
    {
        lock (_work)
        {
            if (_work.Count > 0)
            {
                return true;
            }
        }

        lock (_gate)
        {
            return _total > 0 || _signals.Reader.Count > 0 || _outcomes.Reader.Count > 0;
        }
    }

    /// <summary>Jobs, events or results that a round still has to handle (not merely watched elements).</summary>
    private bool HasRunningWork()
    {
        lock (_work)
        {
            _work.RemoveAll(t => t.IsCompleted);
            if (_work.Count > 0)
            {
                return true;
            }
        }

        return _signals.Reader.Count > 0 || _outcomes.Reader.Count > 0;
    }

    private void Round()
    {
        Collect();
        var now = Now;
        var dispose = new List<IWatchSubscription>();
        var resync = new List<Session>();
        var resubscribe = new List<Node>();
        var due = new List<(Node Node, TreeView View, bool Silent)>();
        var picking = _pickerActive();
        lock (_gate)
        {
            while (_signals.Reader.TryRead(out var signal))
            {
                OnSignal(signal, dispose, resync);
            }

            foreach (var group in _groups.Values.ToArray())
            {
                if (group.StormUntil != 0 && now >= group.StormUntil)
                {
                    group.StormUntil = 0;
                    group.Recent.Clear();
                    ReleaseGroup(group); // its window may have closed during the storm
                }
            }

            foreach (var node in ActiveNodes())
            {
                if (node.Subscription is { IsAlive: false } dead)
                {
                    // The handlers ended on their own (worker replaced after a hang): poll and subscribe again later.
                    dispose.Add(dead);
                    node.Subscription = null;
                    node.Group!.Subscribed--;
                    node.ResubscribeAt = now + (long)_options.StormPause.TotalMilliseconds;
                }

                if (node is { WantsEvents: true, Subscription: null, Busy: false } && node.Group!.StormUntil == 0 && now >= node.ResubscribeAt)
                {
                    node.Busy = true;
                    resubscribe.Add(node);
                }
            }

            if (!picking)
            {
                var budget = _options.RoundBudget - _busy;
                foreach (var node in ActiveNodes()
                    .Where(n => !n.Busy && IsDue(n, now))
                    .OrderBy(n => n.Dirty ? n.DirtySince : n.NextPoll)
                    .Take(Math.Max(0, budget)))
                {
                    node.Busy = true;
                    _busy++;
                    var silent = node.Last is null;
                    node.Dirty = false;
                    due.Add((node, node.Session.View, silent));
                }

                foreach (var group in _groups.Values.Where(g => g.Pending))
                {
                    if (!ActiveNodes().Any(n => n.Group == group && n.Dirty))
                    {
                        group.Pending = false;
                    }
                }
            }
        }

        foreach (var session in resync)
        {
            Send(session, new TreeChangedNotification { Changes = [], Resync = true });
        }

        if (now >= _nextProbe && _probe.IsCompleted)
        {
            _nextProbe = now + (long)_options.PollInterval.TotalMilliseconds;
            IWatchSubscription[] probes;
            lock (_gate)
            {
                probes = ActiveNodes().Where(n => n.Subscription is not null).GroupBy(n => n.Group).Select(g => g.First().Subscription!).ToArray();
            }

            if (probes.Length > 0 || _degraded)
            {
                _probe = ProbeAsync(probes);
                Track(_probe);
            }
        }

        if (dispose.Count > 0)
        {
            Track(DisposeAllAsync(dispose));
        }

        foreach (var node in resubscribe)
        {
            Track(ResubscribeAsync(node));
        }

        foreach (var (node, view, silent) in due)
        {
            Track(EvaluateAsync(node, view, silent));
        }

        Collect();
    }

    /// <summary>Applies finished diffs: notifications per connection, removed elements leave their set.</summary>
    private void Collect()
    {
        var detached = new List<Node>();
        var changes = new Dictionary<Session, List<TreeChange>>();
        var now = Now;
        lock (_gate)
        {
            while (_outcomes.Reader.TryRead(out var outcome))
            {
                var node = outcome.Node;
                if (outcome.Evaluation)
                {
                    _busy--;
                }

                node.Busy = false;
                if (node.State != NodeState.Active)
                {
                    continue;
                }

                node.NextPoll = now + (long)_options.PollInterval.TotalMilliseconds;
                if (outcome.Stale)
                {
                    Detach(node, detached);
                    Add(changes, node.Session, new TreeChange { ElementId = node.ElementId, Kind = TreeChangeKind.Removed });
                    continue;
                }

                if (outcome.State is not { } state)
                {
                    continue;
                }

                var last = node.Last;
                node.Last = state;
                if (last is null || outcome.Silent)
                {
                    continue;
                }

                if (!state.Children.SequenceEqual(last.Children, StringComparer.Ordinal))
                {
                    Add(changes, node.Session, new TreeChange { ElementId = node.ElementId, Kind = TreeChangeKind.Children });
                }

                if (!SameSummary(state.Node, last.Node))
                {
                    Add(changes, node.Session, new TreeChange { ElementId = node.ElementId, Kind = TreeChangeKind.Updated, Node = state.Node });
                }
            }
        }

        if (detached.Count > 0)
        {
            Track(CleanupAsync(detached));
        }

        foreach (var (session, list) in changes)
        {
            Send(session, new TreeChangedNotification { Changes = list });
        }

        static void Add(Dictionary<Session, List<TreeChange>> changes, Session session, TreeChange change)
        {
            if (!changes.TryGetValue(session, out var list))
            {
                changes[session] = list = [];
            }

            list.Add(change);
        }
    }

    /// <summary>Under the lock.</summary>
    private void OnSignal(Signal signal, List<IWatchSubscription> dispose, List<Session> resync)
    {
        var node = signal.Node;
        if (node.State == NodeState.Detached)
        {
            return;
        }

        var group = node.Group;
        if (group is { StormUntil: not 0 })
        {
            return; // stray events of disposed handlers; the group is polled
        }

        if (group is not null)
        {
            group.Recent.Enqueue(signal.At);
            var windowStart = signal.At - (long)_options.StormWindow.TotalMilliseconds;
            while (group.Recent.Count > 0 && group.Recent.Peek() <= windowStart)
            {
                group.Recent.Dequeue();
            }

            if (group.Recent.Count > _options.StormThreshold)
            {
                EnterStorm(group, signal.At, dispose, resync);
                return;
            }
        }

        if (!node.Dirty)
        {
            node.Dirty = true;
            node.DirtySince = signal.At;
        }

        if (group is not null && node.State == NodeState.Active)
        {
            if (!group.Pending)
            {
                group.Pending = true;
                group.FirstPending = signal.At;
            }

            group.LastEvent = Math.Max(group.LastEvent, signal.At);
        }
    }

    /// <summary>Under the lock: handlers of the group off, its elements polled for <see cref="TreeWatchOptions.StormPause"/>, clients resync.</summary>
    private void EnterStorm(Group group, long now, List<IWatchSubscription> dispose, List<Session> resync)
    {
        Interlocked.Increment(ref _storms);
        group.StormUntil = now + (long)_options.StormPause.TotalMilliseconds;
        group.Recent.Clear();
        group.Pending = false;
        foreach (var node in _sessions.Values.SelectMany(s => s.Nodes.Values).Where(n => n.Group == group))
        {
            if (node.Subscription is { } subscription)
            {
                dispose.Add(subscription);
                node.Subscription = null;
                group.Subscribed--;
            }

            node.Dirty = false;
            node.NextPoll = now;
            node.ResubscribeAt = group.StormUntil;
            if (!resync.Contains(node.Session))
            {
                resync.Add(node.Session);
            }
        }

        _log.Info($"tree.watch: event storm in {group.Key}; polling it for {_options.StormPause.TotalSeconds:0.#} s");
    }

    /// <summary>Under the lock.</summary>
    private bool IsDue(Node node, long now)
    {
        var group = node.Group!;
        if (node.Last is null)
        {
            return now >= node.NextPoll; // the initial capture failed: retry at the poll rate
        }

        if (node.Subscription is null || group.StormUntil != 0)
        {
            return now >= node.NextPoll || node.Dirty;
        }

        var eventDue = node.Dirty && group.Pending &&
            (now - group.LastEvent >= (long)_options.Quiet.TotalMilliseconds || now - group.FirstPending >= (long)_options.MaxDelay.TotalMilliseconds);
        return eventDue || (_degraded && now >= node.NextPoll);
    }

    /// <summary>One probe per evented group; a probe that does not answer within the budget counts as "not responding".</summary>
    private async Task ProbeAsync(IReadOnlyList<IWatchSubscription> subscriptions)
    {
        var answers = await Task.WhenAll(subscriptions.Select(async s =>
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                cts.CancelAfter(_options.ProbeTimeout);
                return await s.IsRespondingAsync(cts.Token).WaitAsync(_options.ProbeTimeout, _time).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                return false;
            }
        })).ConfigureAwait(false);
        var degraded = answers.Any(a => !a);
        if (degraded != _degraded)
        {
            _degraded = degraded;
            _log.Info(degraded
                ? "tree.watch: a watched application does not respond; UIA events may be delayed, polling every watched element"
                : "tree.watch: all watched applications respond again");
        }
    }

    private async Task<WatchRejection?> ArmAsync(Node node, TreeView view, CancellationToken cancellationToken)
    {
        var id = node.ElementId;
        WatchRejectionReason? reason = null;
        var pinned = false;
        IWatchSubscription? subscription = null;
        try
        {
            pinned = _elements.Pin(id);
            if (!pinned)
            {
                reason = WatchRejectionReason.Stale;
                return Rejection();
            }

            WatchTarget target;
            using (var timeout = Timeout(cancellationToken))
            {
                try
                {
                    target = await _elements.PrepareWatchAsync(id, () => OnEvent(node), events: true, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    target = new WatchTarget("pending:" + id, null); // a hung target: poll until it answers
                }
            }

            subscription = target.Subscription;
            lock (_gate)
            {
                var group = GroupFor(target.Group);
                if (subscription is not null && group.Subscribed == 0 && _groups.Values.Count(g => g.Subscribed > 0) >= _options.MaxEventWindows)
                {
                    ReleaseGroup(group);
                    reason = WatchRejectionReason.Limit;
                }
                else
                {
                    node.Group = group;
                    group.Nodes++;
                    node.WantsEvents = subscription is not null;
                    if (subscription is not null && group.StormUntil == 0)
                    {
                        node.Subscription = subscription;
                        group.Subscribed++;
                        subscription = null;
                    }
                    else
                    {
                        node.ResubscribeAt = group.StormUntil;
                    }
                }
            }

            if (reason is not null)
            {
                return Rejection();
            }

            if (subscription is { } late)
            {
                subscription = null;
                await late.DisposeAsync().ConfigureAwait(false); // the group is in storm mode: subscribed again afterwards
            }

            try
            {
                using var timeout = Timeout(cancellationToken);
                node.Last = await _elements.CaptureWatchStateAsync(id, view, timeout.Token).ConfigureAwait(false);
            }
            catch (ElementStaleException)
            {
                reason = WatchRejectionReason.Stale;
            }
            catch (Exception ex) when (ex is TimeoutException or ElementAccessDeniedException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Captured on the next round (the first state is never reported as a change).
            }

            lock (_gate)
            {
                RemoveArming(node);
                if (reason is null && !node.Session.Closed && node.Epoch == node.Session.Epoch && Volatile.Read(ref _disposed) == 0)
                {
                    node.State = NodeState.Active;
                    node.NextPoll = Now + (long)_options.PollInterval.TotalMilliseconds;
                    node.Session.Nodes[id] = node;
                    if (node.Dirty && node.Group is { } group)
                    {
                        // Events while arming: the state may already be older than the change.
                        group.Pending = true;
                        group.FirstPending = group.LastEvent = Now;
                    }

                    pinned = false; // the set owns the pin now
                    return null;
                }

                // Stale, or the set was emptied (tree.unwatch, connection end) meanwhile: never join it.
                var detached = new List<Node>();
                node.State = NodeState.Active;
                Detach(node, detached);
                pinned = false;
                Track(CleanupAsync(detached));
            }

            return reason is null ? null : Rejection();
        }
        catch (ElementStaleException)
        {
            reason = WatchRejectionReason.Stale;
            return Rejection();
        }
        catch (Exception ex) when (ex is UnsupportedTechException or ElementAccessDeniedException)
        {
            reason = WatchRejectionReason.Unsupported;
            return Rejection();
        }
        finally
        {
            if (reason is not null || pinned)
            {
                lock (_gate)
                {
                    if (node.State == NodeState.Arming)
                    {
                        node.State = NodeState.Detached;
                        RemoveArming(node);
                        _total--;
                        if (node.Group is { } group)
                        {
                            group.Nodes--;
                            if (node.Subscription is { } owned)
                            {
                                group.Subscribed--;
                                node.Subscription = null;
                                subscription ??= owned;
                            }

                            ReleaseGroup(group);
                        }
                    }
                }
            }

            if (pinned)
            {
                _elements.Unpin(id);
            }

            if (subscription is not null)
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
        }

        WatchRejection Rejection() => new() { ElementId = id, Reason = reason!.Value };
    }

    private async Task CaptureSilentlyAsync(Node node, TreeView view, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (node.State != NodeState.Active)
            {
                return;
            }

            node.Last = null; // a new view: the next state is the new baseline, not a change
        }

        try
        {
            using var timeout = Timeout(cancellationToken);
            var state = await _elements.CaptureWatchStateAsync(node.ElementId, view, timeout.Token).ConfigureAwait(false);
            lock (_gate)
            {
                node.Last ??= state;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // stale or slow: the loop reports it or captures again
        }
    }

    private async Task EvaluateAsync(Node node, TreeView view, bool silent)
    {
        Interlocked.Increment(ref _evaluations);
        WatchState? state = null;
        var stale = false;
        try
        {
            using var timeout = Timeout(_stop.Token);
            state = await _elements.CaptureWatchStateAsync(node.ElementId, view, timeout.Token).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            stale = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_stop.IsCancellationRequested)
        {
            if (!node.Failed)
            {
                node.Failed = true;
                _log.Warn($"tree.watch: {node.ElementId} could not be read ({ex.GetType().Name}: {ex.Message}); retrying");
            }
        }

        if (state is not null)
        {
            node.Failed = false;
        }

        _outcomes.Writer.TryWrite(new Outcome(node, state, stale, silent, Evaluation: true));
    }

    private async Task ResubscribeAsync(Node node)
    {
        IWatchSubscription? subscription = null;
        try
        {
            using var timeout = Timeout(_stop.Token);
            var target = await _elements.PrepareWatchAsync(node.ElementId, () => OnEvent(node), events: true, timeout.Token).ConfigureAwait(false);
            subscription = target.Subscription;
            lock (_gate)
            {
                var group = node.Group!;
                if (node.State == NodeState.Active && subscription is not null && group.StormUntil == 0 &&
                    (group.Subscribed > 0 || _groups.Values.Count(g => g.Subscribed > 0) < _options.MaxEventWindows))
                {
                    node.Subscription = subscription;
                    group.Subscribed++;
                    subscription = null;
                    node.Dirty = true; // changes during the pause: compare once
                    node.DirtySince = Now;
                    group.Pending = true;
                    group.FirstPending = group.LastEvent = Now;
                }
                else
                {
                    node.ResubscribeAt = Now + (long)_options.StormPause.TotalMilliseconds;
                    node.WantsEvents = node.WantsEvents && subscription is not null;
                }
            }
        }
        catch (ElementStaleException)
        {
            _outcomes.Writer.TryWrite(new Outcome(node, null, Stale: true, Silent: false, Evaluation: false));
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_stop.IsCancellationRequested)
        {
            lock (_gate)
            {
                node.ResubscribeAt = Now + (long)_options.StormPause.TotalMilliseconds;
            }
        }
        finally
        {
            if (subscription is not null)
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
        }

        _outcomes.Writer.TryWrite(new Outcome(node, null, Stale: false, Silent: false, Evaluation: false));
    }

    /// <summary>Called on a driver's event thread: only a channel write (CLAUDE.md invariant 3).</summary>
    private void OnEvent(Node node) => _signals.Writer.TryWrite(new Signal(node, Now));

    private async Task ClearAsync(IWatchClient client, bool close)
    {
        var detached = new List<Node>();
        lock (_gate)
        {
            if (!_sessions.TryGetValue(client, out var session))
            {
                return;
            }

            // Elements still arming belong to the old set: they detach themselves when they are done (ArmAsync checks the epoch).
            session.Epoch++;
            session.Arming.Clear();

            foreach (var node in session.Nodes.Values.ToArray())
            {
                Detach(node, detached);
            }

            if (close)
            {
                session.Closed = true;
                _sessions.Remove(client);
            }
        }

        await CleanupAsync(detached).ConfigureAwait(false);
    }

    /// <summary>Under the lock: the element leaves its set; its pin and subscription are released by <see cref="CleanupAsync"/>.</summary>
    private void Detach(Node node, List<Node> detached)
    {
        if (node.State == NodeState.Detached)
        {
            return;
        }

        node.State = NodeState.Detached;
        if (node.Session.Nodes.TryGetValue(node.ElementId, out var current) && ReferenceEquals(current, node))
        {
            node.Session.Nodes.Remove(node.ElementId);
        }

        _total--;
        if (node.Group is { } group)
        {
            group.Nodes--;
            if (node.Subscription is not null)
            {
                group.Subscribed--;
            }

            ReleaseGroup(group);
        }

        detached.Add(node);
    }

    private async Task CleanupAsync(List<Node> detached)
    {
        if (detached.Count == 0)
        {
            return;
        }

        var subscriptions = new List<IWatchSubscription>();
        foreach (var node in detached)
        {
            _elements.Unpin(node.ElementId);
            IWatchSubscription? subscription;
            lock (_gate)
            {
                subscription = node.Subscription;
                node.Subscription = null;
            }

            if (subscription is not null)
            {
                subscriptions.Add(subscription);
            }
        }

        await DisposeAllAsync(subscriptions).ConfigureAwait(false);
    }

    private async Task DisposeAllAsync(IReadOnlyList<IWatchSubscription> subscriptions)
    {
        if (subscriptions.Count == 0)
        {
            return;
        }

        var all = Task.WhenAll(subscriptions.Select(async s =>
        {
            try
            {
                await s.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warn($"tree.watch: removing event handlers failed: {ex.GetType().Name}: {ex.Message}");
            }
        }));
        try
        {
            // A hung target delays only this cleanup; its lane's watchdog abandons the call.
            await all.WaitAsync(_options.CleanupTimeout, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _log.Warn("tree.watch: removing event handlers takes longer than expected (hung target?)");
        }
    }

    /// <summary>
    /// Queues changes for a connection. At most one notification is in flight per connection; what arrives meanwhile is merged into the
    /// next one, and a backlog over <see cref="TreeWatchOptions.MaxOutbox"/> changes becomes a single <c>resync</c> (a stalled client
    /// never makes the daemon's queue grow).
    /// </summary>
    private void Send(Session session, TreeChangedNotification notification)
    {
        lock (_gate)
        {
            if (session.Closed)
            {
                return;
            }

            session.OutboxResync |= notification.Resync == true;
            session.Outbox.AddRange(notification.Changes);
            if (session.Outbox.Count > _options.MaxOutbox)
            {
                session.Outbox.Clear();
                session.OutboxResync = true;
            }

            if (!session.Sending)
            {
                session.Sending = true;
                Track(Task.Run(() => SendLoopAsync(session)));
            }
        }
    }

    private async Task SendLoopAsync(Session session)
    {
        while (true)
        {
            TreeChangedNotification next;
            lock (_gate)
            {
                if (session.Closed || (session.Outbox.Count == 0 && !session.OutboxResync))
                {
                    session.Sending = false;
                    return;
                }

                next = new TreeChangedNotification { Changes = [.. session.Outbox], Resync = session.OutboxResync ? true : null };
                session.Outbox.Clear();
                session.OutboxResync = false;
            }

            Task send;
            try
            {
                send = session.Client.NotifyTreeChangedAsync(next);
            }
            catch (Exception ex)
            {
                _log.Warn($"tree.watch: notifying client #{session.Client.Id} failed: {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            try
            {
                await send.WaitAsync(_options.SendTimeout, _time).ConfigureAwait(false);
                session.Stalled = false;
            }
            catch (TimeoutException)
            {
                if (!session.Stalled)
                {
                    session.Stalled = true;
                    _log.Warn($"tree.watch: client #{session.Client.Id} does not read its notifications; merging further changes");
                }

                // The write is still queued in the connection: wait for it (or the end of the connection) before the next one.
                try
                {
                    await send.WaitAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    lock (_gate)
                    {
                        session.Sending = false;
                    }

                    return;
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"tree.watch: notifying client #{session.Client.Id} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void Track(Task task)
    {
        lock (_work)
        {
            _work.RemoveAll(t => t.IsCompleted);
            if (!task.IsCompleted)
            {
                _work.Add(task);
            }
        }
    }

    private CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        cts.CancelAfter(_options.CallTimeout);
        return cts;
    }

    /// <summary>A reservation whose arming never started (the call was cancelled while it waited for a slot).</summary>
    private void Abandon(Node node)
    {
        lock (_gate)
        {
            if (node.State == NodeState.Arming)
            {
                node.State = NodeState.Detached;
                RemoveArming(node);
                _total--;
            }
        }
    }

    /// <summary>Under the lock: the reservation of this node (not a newer one of the same id after an unwatch).</summary>
    private static void RemoveArming(Node node)
    {
        if (node.Session.Arming.TryGetValue(node.ElementId, out var current) && ReferenceEquals(current, node))
        {
            node.Session.Arming.Remove(node.ElementId);
        }
    }

    /// <summary>Under the lock.</summary>
    private IEnumerable<Node> ActiveNodes() => _sessions.Values.SelectMany(s => s.Nodes.Values).Where(n => n.State == NodeState.Active);

    /// <summary>Under the lock.</summary>
    private Group GroupFor(string key)
    {
        if (!_groups.TryGetValue(key, out var group))
        {
            _groups[key] = group = new Group(key);
        }

        return group;
    }

    /// <summary>Under the lock.</summary>
    private void ReleaseGroup(Group group)
    {
        if (group.Nodes <= 0 && group.StormUntil == 0)
        {
            _groups.Remove(group.Key);
        }
    }

    /// <summary>The fields the diff compares (everything a client shows of the element; the elementId is the same by construction).</summary>
    internal static bool SameSummary(NodeSummary a, NodeSummary b) =>
        a.Role == b.Role && a.Name == b.Name && a.AutomationId == b.AutomationId && a.ClassName == b.ClassName && a.FrameworkId == b.FrameworkId &&
        a.Pid == b.Pid && a.Process == b.Process && a.Rect == b.Rect && a.IsOffscreen == b.IsOffscreen && a.HasChildren == b.HasChildren &&
        (a.AlternateTechs ?? []).SequenceEqual(b.AlternateTechs ?? [], StringComparer.Ordinal);

    private enum NodeState
    {
        Arming,
        Active,
        Detached,
    }

    private readonly record struct Signal(Node Node, long At);

    /// <param name="Evaluation">A diff (counts against the round budget), not a re-subscription.</param>
    private sealed record Outcome(Node Node, WatchState? State, bool Stale, bool Silent, bool Evaluation);

    private sealed class Session(IWatchClient client)
    {
        public IWatchClient Client { get; } = client;

        public TreeView View { get; set; } = TreeView.Control;

        public Dictionary<string, Node> Nodes { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, Node> Arming { get; } = new(StringComparer.Ordinal);

        /// <summary>Increases with every emptying of the set (<c>tree.unwatch</c>, connection end).</summary>
        public int Epoch { get; set; }

        public bool Closed { get; set; }

        /// <summary>Changes waiting for the client (merged while a notification is in flight).</summary>
        public List<TreeChange> Outbox { get; } = [];

        public bool OutboxResync { get; set; }

        /// <summary>A send loop runs for this connection.</summary>
        public bool Sending { get; set; }

        /// <summary>The last send hit the timeout (logged once until a send succeeds).</summary>
        public bool Stalled { get; set; }
    }

    private sealed class Node(Session session, string elementId)
    {
        public Session Session { get; } = session;

        public string ElementId { get; } = elementId;

        /// <summary><see cref="Session.Epoch"/> when the element was added.</summary>
        public int Epoch { get; init; }

        public NodeState State { get; set; }

        public Group? Group { get; set; }

        public IWatchSubscription? Subscription { get; set; }

        /// <summary>The driver offered events (subscribe again after a storm or a lost subscription).</summary>
        public bool WantsEvents { get; set; }

        public WatchState? Last { get; set; }

        public bool Dirty { get; set; }

        public long DirtySince { get; set; }

        public long NextPoll { get; set; }

        public long ResubscribeAt { get; set; }

        /// <summary>A diff or re-subscription is running.</summary>
        public bool Busy { get; set; }

        /// <summary>The last diff failed (logged once until it succeeds).</summary>
        public bool Failed { get; set; }
    }

    private sealed class Group(string key)
    {
        public string Key { get; } = key;

        public int Nodes { get; set; }

        /// <summary>Elements of the group with a live subscription (the window limit counts groups with at least one).</summary>
        public int Subscribed { get; set; }

        /// <summary>Event times within the storm window (token bucket).</summary>
        public Queue<long> Recent { get; } = new();

        public bool Pending { get; set; }

        public long FirstPending { get; set; }

        public long LastEvent { get; set; }

        /// <summary>Polling instead of events until this time; 0 = no storm.</summary>
        public long StormUntil { get; set; }
    }
}
