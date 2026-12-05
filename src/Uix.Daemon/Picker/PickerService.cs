using System.Diagnostics;
using Uix.Daemon.Elements;
using Uix.Daemon.Selectors;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Picker;

/// <summary>
/// Owns the single picker session of the daemon.
/// Safety rule: whenever the owning client disconnects, the picker is cancelled immediately —
/// hooks removed, overlay hidden (SPEC F1, ARCHITECTURE §7).
/// F2 pauses the session for <see cref="PauseDuration"/>: the overlay stays on the last element with a countdown, the
/// hooks let clicks through (<see cref="PickerInputFilter"/>), and afterwards hovering resumes at the mouse position.
/// </summary>
/// <param name="selectors">Generates the selector of <c>picker.picked</c>; <c>null</c> = no selector (tests).</param>
public sealed class PickerService(IPickerPlatform platform, IElementService elements, IDaemonLog log, SelectorService? selectors = null)
    : IAsyncDisposable
{
    /// <summary>Minimum interval between two hover lookups (~60 Hz).</summary>
    public static readonly TimeSpan HoverInterval = TimeSpan.FromMilliseconds(16);

    private readonly Lock _gate = new();
    private Session? _active;

    /// <summary>Length of an F2 pause; the hooks use <see cref="PickerInputFilter.PauseDuration"/> (tests shorten it here).</summary>
    internal TimeSpan PauseDuration { get; init; } = PickerInputFilter.PauseDuration;
    private bool _shutDown;

    /// <summary>Exclusion with the recorder (S27, SPEC-PHASE5 §6.1); <c>null</c> = none (tests of the picker alone).</summary>
    internal Recorder.InputExclusion? Exclusion { get; init; }

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _active is not null;
            }
        }
    }

    /// <summary>Completes when the current session (if any) has fully ended; for tests.</summary>
    public Task CurrentSessionEnded
    {
        get
        {
            lock (_gate)
            {
                return _active?.Ended.Task ?? Task.CompletedTask;
            }
        }
    }

    /// <param name="tech">
    /// Preferred driver while hovering (SPEC-PHASE3 §3.5, <c>picker.start { tech }</c>): where it has nothing, the host's element
    /// is shown. <c>null</c> = the router decides.
    /// </param>
    /// <exception cref="UnsupportedTechException">No such driver, or it is not ready (checked before the hooks are installed).</exception>
    public async Task StartAsync(IPickerClient owner, string? tech = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (tech is not null && !elements.Drivers.TryGet(tech, out _))
        {
            throw new UnsupportedTechException($"No driver for tech '{tech}'. Available: {string.Join(", ", elements.Drivers.All.Select(d => d.Tech))}.");
        }

        if (tech is not null && elements.DriverStatuses.FirstOrDefault(s => string.Equals(s.Tech, tech, StringComparison.OrdinalIgnoreCase)) is
            { State: not DriverState.Ready } status)
        {
            throw new UnsupportedTechException($"The '{status.Tech}' driver is not available: {status.Detail ?? status.State.ToString()}");
        }

        Session session;
        lock (_gate)
        {
            if (_shutDown)
            {
                throw new ObjectDisposedException(nameof(PickerService));
            }

            if (_active is not null)
            {
                throw new PickerBusyException(_active.Owner.Id == owner.Id
                    ? "The picker is already running for this client."
                    : "The picker is already in use by another client.");
            }

            Exclusion?.EnterPicker(); // S27: no pick while a recording runs
            session = _active = new Session(owner) { Tech = tech };
        }

        try
        {
            session.Input = await platform.StartInputAsync().ConfigureAwait(false);
            session.InputReady.TrySetResult();
        }
        catch (Exception ex)
        {
            session.InputReady.TrySetException(ex);
            lock (_gate)
            {
                if (_active == session)
                {
                    _active = null;
                    Exclusion?.ExitPicker();
                }
            }

            session.Ended.TrySetResult();
            throw;
        }

        log.Info($"picker started (client #{owner.Id})");
        session.Loop = Task.WhenAll(RunHoverLoopAsync(session), RunEventLoopAsync(session));
    }

    /// <summary>Cancels the active session (if any); the owner receives <c>picker.cancelled</c>.</summary>
    public Task CancelAsync(PickerCancelReason reason)
    {
        var session = Current();
        return session is null ? Task.CompletedTask : FinishAsync(session, Outcome.Cancelled(reason));
    }

    /// <summary>Must be called when a client connection ends. Cancels its picker without notifying it.</summary>
    public Task OnClientDisconnectedAsync(IPickerClient client)
    {
        var session = Current();
        return session is not null && session.Owner.Id == client.Id
            ? FinishAsync(session, Outcome.OwnerGone)
            : Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        Session? session;
        lock (_gate)
        {
            _shutDown = true;
            session = _active;
        }

        if (session is not null)
        {
            await FinishAsync(session, Outcome.Cancelled(PickerCancelReason.Shutdown)).ConfigureAwait(false);
        }
    }

    private Session? Current()
    {
        lock (_gate)
        {
            return _active;
        }
    }

    private async Task RunHoverLoopAsync(Session session)
    {
        var ct = session.Cts.Token;
        var sinceLastQuery = Stopwatch.StartNew();
        try
        {
            while (await session.Input!.Moves.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                var wait = HoverInterval - sinceLastQuery.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                if (!session.Input.Moves.TryRead(out var move))
                {
                    continue;
                }

                session.LastMove = move;
                if (session.IsPaused)
                {
                    continue; // F2: the overlay stays where it is until the pause ends
                }

                sinceLastQuery.Restart();
                if (!await HoverLatestAsync(session, move, ct).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Error($"picker hover loop failed: {ex}");
            _ = FinishAsync(session, Outcome.Cancelled(PickerCancelReason.Shutdown));
        }
    }

    private async Task RunEventLoopAsync(Session session)
    {
        var ct = session.Cts.Token;
        try
        {
            await foreach (var input in session.Input!.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                switch (input.Kind)
                {
                    case PickerInputKind.Cancel:
                        _ = FinishAsync(session, Outcome.Cancelled(PickerCancelReason.User));
                        return;

                    case PickerInputKind.Pause:
                        StartPause(session);
                        continue;

                    case PickerInputKind.Click:
                        var located = await LocateAsync(session, input.X, input.Y, ct).ConfigureAwait(false);
                        if (located is null)
                        {
                            log.Warn($"picker: no element at {input.X},{input.Y}; click ignored");
                            continue;
                        }

                        _ = FinishAsync(session, Outcome.Picked(located.Node));
                        return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Error($"picker event loop failed: {ex}");
            _ = FinishAsync(session, Outcome.Cancelled(PickerCancelReason.Shutdown));
        }
    }

    /// <summary>A hit test running longer than this is dropped once the mouse has moved on (S8).</summary>
    internal static readonly TimeSpan SlowLookup = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Hover at <paramref name="move"/>, but drop a slow hit test (e.g. over a hung application) as soon as a newer mouse
    /// position is waiting: with one UIA worker lane per process, the lookup at the new position does not queue behind it,
    /// so the overlay keeps following the mouse over other applications.
    /// </summary>
    /// <returns><c>false</c> if the owner is unreachable (the session is then being cancelled).</returns>
    private async Task<bool> HoverLatestAsync(Session session, PickerInputEvent move, CancellationToken ct)
    {
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var hover = HoverAsync(session, move.X, move.Y, lookup.Token);
        var slow = Stopwatch.StartNew();
        while (!hover.IsCompleted)
        {
            if (slow.Elapsed >= SlowLookup && session.Input!.Moves.TryPeek(out _))
            {
                await lookup.CancelAsync().ConfigureAwait(false);
                try
                {
                    return await hover.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return true; // dropped: the loop continues with the newer position
                }
            }

            await Task.WhenAny(hover, Task.Delay(slow.Elapsed < SlowLookup ? SlowLookup - slow.Elapsed : TimeSpan.FromMilliseconds(20), ct))
                .ConfigureAwait(false);
            if (ct.IsCancellationRequested && !hover.IsCompleted)
            {
                await lookup.CancelAsync().ConfigureAwait(false); // session ended: do not spin until the lookup gives up
            }
        }

        return await hover.ConfigureAwait(false);
    }

    /// <returns><c>false</c> if the owner is unreachable (the session is then being cancelled).</returns>
    private async Task<bool> HoverAsync(Session session, int x, int y, CancellationToken ct)
    {
        var located = await LocateAsync(session, x, y, ct).ConfigureAwait(false);
        if (located is null || session.IsPaused || !session.TrySetHovered(located))
        {
            return true;
        }

        await ShowAsync(located.Node).ConfigureAwait(false);
        if (await HideIfEndedAsync(session).ConfigureAwait(false))
        {
            return true;
        }

        return await TryNotifyAsync(session, c => c.NotifyHoverAsync(located.Node)).ConfigureAwait(false);
    }

    /// <summary>
    /// Safety (invariant 4a): an overlay update that raced with the end of the session must not leave the frame on screen.
    /// </summary>
    /// <returns><c>true</c> if the session has ended (the overlay was hidden again).</returns>
    private async Task<bool> HideIfEndedAsync(Session session)
    {
        if (!session.Cts.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            await platform.HideHighlightAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"picker: hiding overlay failed: {ex.Message}");
        }

        return true;
    }

    /// <summary>F2 (again): (re)starts the pause and its countdown.</summary>
    private void StartPause(Session session)
    {
        var pause = session.BeginPause();
        log.Info($"picker paused for {PauseDuration.TotalSeconds:0} s (F2, client #{session.Owner.Id})");
        _ = TryNotifyAsync(session, c => c.NotifyPausedAsync((int)PauseDuration.TotalMilliseconds));
        _ = RunPauseAsync(session, pause);
    }

    /// <summary>Countdown on the overlay (label of the last element), then hovering resumes at the mouse position.</summary>
    private async Task RunPauseAsync(Session session, CancellationToken pause)
    {
        try
        {
            var end = Stopwatch.StartNew();
            while (end.Elapsed < PauseDuration)
            {
                var remaining = PauseDuration - end.Elapsed;
                if (session.Hovered?.Rect is { } r && !pause.IsCancellationRequested)
                {
                    await platform.ShowHighlightAsync(new ScreenRect(r.X, r.Y, r.Width, r.Height),
                        $"Paused · {Math.Ceiling(remaining.TotalSeconds):0} s · clicks go to the app").ConfigureAwait(false);
                    await HideIfEndedAsync(session).ConfigureAwait(false);
                }

                var tick = TimeSpan.FromMilliseconds(remaining.TotalMilliseconds % 1000 is var ms && ms > 0 ? ms : 1000);
                await Task.Delay(tick, pause).ConfigureAwait(false);
            }

            if (!session.EndPause(pause))
            {
                return; // a newer pause took over
            }

            log.Info($"picker resumed (client #{session.Owner.Id})");
            if (session.LastMove is { } move)
            {
                await HoverAsync(session, move.X, move.Y, session.Cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // a newer pause or the end of the session
        }
        catch (Exception ex)
        {
            log.Warn($"picker: pause countdown failed: {ex.Message}");
        }
    }

    private async Task<LocatedNode?> LocateAsync(Session session, int x, int y, CancellationToken ct)
    {
        try
        {
            return session.Tech is null
                ? await elements.FromPointAsync(x, y, ct).ConfigureAwait(false)
                : await elements.FromPointAsync(x, y, session.Tech, strict: false, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            log.Warn($"picker: element lookup at {x},{y} timed out ({ex.Message})");
            return null;
        }
    }

    /// <summary>Budget for path and selector of a pick together (SPEC §6.4: ancestors empty / selector absent beyond it).</summary>
    public static readonly TimeSpan PickedBudget = TimeSpan.FromMilliseconds(ProtocolLimits.PickerGenerateTimeoutMs);

    /// <summary>Control-View path of the picked element within the budget; failures only cost the path, never the pick.</summary>
    private async Task<IReadOnlyList<NodeSummary>> TryGetPathAsync(NodeSummary node, CancellationToken budget)
    {
        try
        {
            return await elements.GetPathAsync(node.ElementId, TreeView.Control, budget).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            log.Warn($"picker: path of the picked element took longer than {PickedBudget.TotalMilliseconds:0} ms; sent without it");
            return [];
        }
        catch (Exception ex)
        {
            log.Warn($"picker: path of the picked element could not be resolved ({ex.GetType().Name}: {ex.Message})");
            return [];
        }
    }

    /// <summary>Selector for the picked element within the budget; failures only cost the selector, never the pick.</summary>
    private async Task<SelectorGenerateResult?> TryGenerateAsync(NodeSummary node, CancellationToken budget)
    {
        if (selectors is null)
        {
            return null;
        }

        try
        {
            return await selectors.GenerateAsync(node.ElementId, PickedBudget, budget).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"picker: no selector for the picked element ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    private async Task ShowAsync(NodeSummary node)
    {
        try
        {
            if (node.Rect is { } r)
            {
                await platform.ShowHighlightAsync(new ScreenRect(r.X, r.Y, r.Width, r.Height), NodeLabels.For(node)).ConfigureAwait(false);
            }
            else
            {
                await platform.HideHighlightAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            log.Warn($"picker: overlay update failed: {ex.Message}");
        }
    }

    /// <returns><c>false</c> if the owner is unreachable (the session is then being cancelled).</returns>
    private async Task<bool> TryNotifyAsync(Session session, Func<IPickerClient, Task> notify)
    {
        try
        {
            await notify(session.Owner).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"picker: client #{session.Owner.Id} unreachable ({ex.GetType().Name}); cancelling");
            _ = FinishAsync(session, Outcome.OwnerGone);
            return false;
        }
    }

    private async Task FinishAsync(Session session, Outcome outcome)
    {
        lock (_gate)
        {
            if (session.Finishing)
            {
                return;
            }

            session.Finishing = true;
        }

        await session.Cts.CancelAsync().ConfigureAwait(false);
        session.EndPause(null);

        // Tear down first (safety), notify afterwards.
        try
        {
            await session.InputReady.Task.ConfigureAwait(false);
            await session.Input!.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"picker: stopping input failed: {ex.Message}");
        }

        try
        {
            await platform.HideHighlightAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"picker: hiding overlay failed: {ex.Message}");
        }

        lock (_gate)
        {
            if (_active == session)
            {
                _active = null;
                Exclusion?.ExitPicker();
            }
        }

        log.Info($"picker ended (client #{session.Owner.Id}): {outcome.Describe()}");

        try
        {
            switch (outcome.Kind)
            {
                case OutcomeKind.Picked:
                    IReadOnlyList<NodeSummary> ancestors;
                    SelectorGenerateResult? generated;
                    // Path and selector are resolved only now, after hooks and overlay are gone (teardown first), side by side
                    // and within one budget: a hung target delays the pick by at most PickedBudget (S8).
                    using (var budget = new CancellationTokenSource(PickedBudget))
                    {
                        var pathTask = TryGetPathAsync(outcome.Node!, budget.Token);
                        var generateTask = TryGenerateAsync(outcome.Node!, budget.Token);
                        await Task.WhenAll(pathTask, generateTask).ConfigureAwait(false);
                        ancestors = await pathTask.ConfigureAwait(false);
                        generated = await generateTask.ConfigureAwait(false);
                    }

                    await session.Owner.NotifyPickedAsync(new PickerPickedNotification
                    {
                        Node = outcome.Node!,
                        Ancestors = ancestors,
                        Selector = generated?.Text,
                        Unique = generated?.Unique,
                        Model = generated?.Model,
                    }).ConfigureAwait(false);
                    break;
                case OutcomeKind.Cancelled:
                    await session.Owner.NotifyCancelledAsync(outcome.Reason).ConfigureAwait(false);
                    break;
                case OutcomeKind.OwnerGone:
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Warn($"picker: final notification to client #{session.Owner.Id} failed: {ex.Message}");
        }
        finally
        {
            session.Ended.TrySetResult();
        }
    }

    private enum OutcomeKind
    {
        Picked,
        Cancelled,
        OwnerGone,
    }

    private sealed record Outcome(OutcomeKind Kind, NodeSummary? Node, PickerCancelReason Reason)
    {
        public static Outcome OwnerGone { get; } = new(OutcomeKind.OwnerGone, null, PickerCancelReason.Request);

        public static Outcome Picked(NodeSummary node) => new(OutcomeKind.Picked, node, PickerCancelReason.Request);

        public static Outcome Cancelled(PickerCancelReason reason) => new(OutcomeKind.Cancelled, null, reason);

        public string Describe() => Kind switch
        {
            OutcomeKind.Picked => $"picked {Node!.Role} '{Node.Name}'",
            OutcomeKind.Cancelled => $"cancelled ({Reason})",
            _ => "owner disconnected",
        };
    }

    private sealed class Session(IPickerClient owner)
    {
        private readonly Lock _gate = new();
        private CancellationTokenSource? _pause;
        private string? _hoveredIdentity;

        public IPickerClient Owner { get; } = owner;

        /// <summary>Preferred driver (<c>picker.start { tech }</c>), <c>null</c> = the router decides.</summary>
        public string? Tech { get; init; }

        /// <summary>Latest mouse position (also during a pause, to resume there).</summary>
        public PickerInputEvent? LastMove { get; set; }

        /// <summary>Element under the overlay (the countdown is shown on it).</summary>
        public NodeSummary? Hovered { get; private set; }

        public bool IsPaused
        {
            get
            {
                lock (_gate)
                {
                    return _pause is not null;
                }
            }
        }

        /// <summary>False if the element is already the hovered one.</summary>
        public bool TrySetHovered(LocatedNode located)
        {
            lock (_gate)
            {
                if (located.IdentityKey == _hoveredIdentity)
                {
                    return false;
                }

                _hoveredIdentity = located.IdentityKey;
                Hovered = located.Node;
                return true;
            }
        }

        /// <summary>Starts (or restarts) a pause; the token ends with a newer pause or the session.</summary>
        public CancellationToken BeginPause()
        {
            lock (_gate)
            {
                _pause?.Cancel();
                _pause?.Dispose();
                _pause = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token);
                return _pause.Token;
            }
        }

        /// <summary>Ends the pause that <paramref name="token"/> belongs to (<c>null</c> = any); the next hover is reported again.</summary>
        public bool EndPause(CancellationToken? token)
        {
            lock (_gate)
            {
                if (_pause is null || (token is { } t && _pause.Token != t))
                {
                    return false;
                }

                _pause.Dispose();
                _pause = null;
                _hoveredIdentity = null;
                return true;
            }
        }

        public CancellationTokenSource Cts { get; } = new();

        public TaskCompletionSource InputReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IPickerInput? Input { get; set; }

        public Task? Loop { get; set; }

        public bool Finishing { get; set; }
    }
}
