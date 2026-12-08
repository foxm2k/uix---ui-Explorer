using System.Diagnostics;
using Uix.Core.Actions;
using Uix.Core.Selectors;
using Uix.Daemon.Elements;
using Uix.Daemon.Picker;
using Uix.Daemon.Selectors;
using Uix.Platform.Windows.Input;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Recorder;

/// <summary>
/// The action recorder (SPEC-PHASE5 §6, ARCHITECTURE §6.7): one recording per daemon, owned by the connection that started it.
/// Pass-through hooks feed an event loop that bundles clicks, field texts and named keys into steps; targets come from hover
/// tracking or a hit test, selectors from a generator queue. Text comes from the field's value when the focus leaves it; keys are
/// only counted (D14). Nothing is stored or logged: steps go only to the owner (CLAUDE.md invariants 19, 23). The owner's
/// disconnect removes the hooks at once (invariant 4a).
/// </summary>
public sealed partial class RecorderService(
    IRecorderPlatform platform, IElementService elements, RecorderTargets targets, InputExclusion exclusion, IDaemonLog log, SelectorService? selectors = null)
    : IAsyncDisposable
{
    /// <summary>Minimum interval between two hover lookups (~60 Hz, like the picker).</summary>
    public static readonly TimeSpan HoverInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>A hovered element is reused for a click when it is at most this old …</summary>
    public const int HoverMaxAgeMs = 150;

    /// <summary>… and at most this far from the click point (SPEC-PHASE5 §6.3).</summary>
    public const int HoverMaxDistance = 4;

    /// <summary>A hit test running longer than this is dropped once the mouse has moved on.</summary>
    internal static readonly TimeSpan SlowLookup = TimeSpan.FromMilliseconds(150);

    /// <summary>Budget of a hit test or focus query on the event loop.</summary>
    internal static readonly TimeSpan LookupBudget = TimeSpan.FromSeconds(1);

    /// <summary>Budget of a classification once a step needs it (it started at the click; past this the text is redacted).</summary>
    internal static readonly TimeSpan ClassifyBudget = TimeSpan.FromSeconds(1);

    /// <summary>Budget of reading a field's value at the flush.</summary>
    internal static readonly TimeSpan ValueBudget = TimeSpan.FromSeconds(1);

    /// <summary>The value is sampled this long after the last key (used if the final read fails).</summary>
    internal TimeSpan SampleDelay { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Time for the application to move the focus after Tab before the recorder checks it.</summary>
    internal TimeSpan FocusSettle { get; init; } = TimeSpan.FromMilliseconds(120);

    /// <summary>Budget of one selector (SPEC-PHASE5 §6.3).</summary>
    public static readonly TimeSpan GenerateBudget = TimeSpan.FromMilliseconds(ProtocolLimits.RecorderGenerateTimeoutMs);

    /// <summary>How long <c>recorder.stop</c> waits for selectors that are still being generated.</summary>
    internal TimeSpan StopDrainBudget { get; init; } = TimeSpan.FromSeconds(5);

    public const string WarningDrag = "DragNotRecorded";
    public const string WarningNotUnique = "SelectorNotUnique";
    public const string WarningUnverified = "SelectorUnverified";
    public const string WarningNoSelector = "NoSelector";
    public const string WarningNoTarget = "NoTarget";

    private readonly Lock _gate = new();
    private RecorderSession? _active;
    private bool _shutDown;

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

    /// <summary>Completes when the current recording (if any) has fully ended; for tests.</summary>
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

    /// <exception cref="PickerBusyException">A recording, a pick or an executed action is running.</exception>
    /// <exception cref="UnsupportedTechException">No such driver, or it is not ready.</exception>
    public async Task StartAsync(IRecorderClient owner, string? preferTech = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (preferTech is not null && !elements.Drivers.TryGet(preferTech, out _))
        {
            throw new UnsupportedTechException($"No driver for tech '{preferTech}'. Available: {string.Join(", ", elements.Drivers.All.Select(d => d.Tech))}.");
        }

        if (preferTech is not null && elements.DriverStatuses.FirstOrDefault(s => string.Equals(s.Tech, preferTech, StringComparison.OrdinalIgnoreCase)) is
            { State: not DriverState.Ready } status)
        {
            throw new UnsupportedTechException($"The '{status.Tech}' driver is not available: {status.Detail ?? status.State.ToString()}");
        }

        RecorderSession session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_shutDown, this);
            if (_active is not null)
            {
                throw new PickerBusyException(_active.Owner.Id == owner.Id
                    ? "A recording is already running for this client."
                    : "A recording is already running for another client.");
            }

            exclusion.EnterRecorder();
            session = _active = new RecorderSession(owner, preferTech);
        }

        // Held while the hooks go in: a disconnect or shutdown meanwhile (FinishAsync) waits for it and removes them again.
        await session.Transitions.WaitAsync().ConfigureAwait(false);
        try
        {
            session.NotifyLoop = RunNotificationsAsync(session);
            session.GenerateLoop = RunGeneratorAsync(session);
            session.CapsLock = platform.CapsLockOn;
            await StartRunAsync(session).ConfigureAwait(false);
            await platform.ShowBadgeAsync(paused: false).ConfigureAwait(false);
            if (session.Finishing)
            {
                log.Info($"recorder: client #{owner.Id} went away while the recording started");
                return;
            }

            log.Info($"recorder started (client #{owner.Id})");
            Notify(session, c => c.NotifyStateAsync(new RecorderStateNotification { State = RecorderState.Recording }));
        }
        catch
        {
            await AbortStartAsync(session).ConfigureAwait(false);
            throw;
        }
        finally
        {
            session.Transitions.Release();
        }
    }

    /// <summary>Removes the hooks; the field being typed into is flushed first (its step is sent).</summary>
    /// <exception cref="RecorderNotActiveException">The caller has no recording.</exception>
    public async Task PauseAsync(IRecorderClient caller)
    {
        var session = Owned(caller);
        await session.Transitions.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.Paused || session.Finishing)
            {
                return;
            }

            session.Paused = true;
            await StopRunAsync(session).ConfigureAwait(false);
            await FlushFieldAsync(session, session.Life.Token).ConfigureAwait(false);
            session.ResetInputContext(); // the user may click or type anywhere while paused
            if (session.Finishing)
            {
                return;
            }

            await platform.ShowBadgeAsync(paused: true).ConfigureAwait(false);
            log.Info($"recorder paused (client #{caller.Id})");
            Notify(session, c => c.NotifyStateAsync(new RecorderStateNotification { State = RecorderState.Paused }));
            await DeliveredAsync(session).ConfigureAwait(false); // the client sees the flushed step before the response
        }
        finally
        {
            session.Transitions.Release();
        }
    }

    /// <exception cref="RecorderNotActiveException">The caller has no recording.</exception>
    public async Task ResumeAsync(IRecorderClient caller)
    {
        var session = Owned(caller);
        await session.Transitions.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!session.Paused || session.Finishing)
            {
                return;
            }

            session.ResetInputContext();
            await StartRunAsync(session).ConfigureAwait(false);
            if (session.Finishing)
            {
                await StopRunAsync(session).ConfigureAwait(false);
                return;
            }

            session.Paused = false;
            await platform.ShowBadgeAsync(paused: false).ConfigureAwait(false);
            log.Info($"recorder resumed (client #{caller.Id})");
            Notify(session, c => c.NotifyStateAsync(new RecorderStateNotification { State = RecorderState.Recording }));
        }
        finally
        {
            session.Transitions.Release();
        }
    }

    /// <summary>Ends the recording: hooks out, badge away, last field flushed, pending selectors awaited; returns every step.</summary>
    /// <exception cref="RecorderNotActiveException">The caller has no recording.</exception>
    public async Task<IReadOnlyList<RecordedStep>> StopAsync(IRecorderClient caller)
    {
        var session = Owned(caller);
        return await FinishAsync(session, flush: true, reason: "request").ConfigureAwait(false);
    }

    /// <summary>Must be called when a connection ends: its recording ends at once, without notifications (invariant 4a).</summary>
    public Task OnClientDisconnectedAsync(IRecorderClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        RecorderSession? session;
        lock (_gate)
        {
            session = _active;
        }

        return session is not null && session.Owner.Id == client.Id ? FinishAsync(session, flush: false, reason: null) : Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        RecorderSession? session;
        lock (_gate)
        {
            _shutDown = true;
            session = _active;
        }

        if (session is not null)
        {
            await FinishAsync(session, flush: false, reason: "shutdown").ConfigureAwait(false);
        }
    }

    private RecorderSession Owned(IRecorderClient caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        lock (_gate)
        {
            return _active is { } session && session.Owner.Id == caller.Id && !session.Finishing
                ? session
                : throw new RecorderNotActiveException("No recording is running for this connection (recorder.start).");
        }
    }

    /// <summary>Lets picks and executed actions run again; once per recording (abort and finish may both get here).</summary>
    private void ReleaseExclusion(RecorderSession session)
    {
        if (Interlocked.Exchange(ref session.ExclusionReleased, 1) == 0)
        {
            exclusion.ExitRecorder();
        }
    }

    private async Task AbortStartAsync(RecorderSession session)
    {
        lock (_gate)
        {
            session.Finishing = true;
            if (_active == session)
            {
                _active = null;
            }
        }

        if (session.Run is { } run)
        {
            await SafeAsync(() => run.Input.StopAsync(), "removing the hooks").ConfigureAwait(false);
        }

        await SafeAsync(platform.HideBadgeAsync, "hiding the badge").ConfigureAwait(false);
        session.Notifications.Writer.TryComplete();
        session.Generate.Writer.TryComplete();
        await session.Life.CancelAsync().ConfigureAwait(false);
        ReleaseExclusion(session);
        session.Ended.TrySetResult([]);
    }

    /// <param name="reason"><c>null</c> = the owner is gone (no notification).</param>
    private async Task<IReadOnlyList<RecordedStep>> FinishAsync(RecorderSession session, bool flush, string? reason)
    {
        bool already;
        lock (_gate)
        {
            already = session.Finishing;
            session.Finishing = true;
        }

        if (already)
        {
            return await session.Ended.Task.ConfigureAwait(false);
        }

        try
        {
            // Safety first: hooks out and badge away before anything else (invariant 4a).
            if (reason is null)
            {
                await session.Life.CancelAsync().ConfigureAwait(false);
            }

            await StopRunAsync(session).ConfigureAwait(false);
            await SafeAsync(platform.HideBadgeAsync, "hiding the badge").ConfigureAwait(false);

            // A pause or resume in progress ends first; whatever it installed or showed is removed again.
            await session.Transitions.WaitAsync().ConfigureAwait(false);
            await StopRunAsync(session).ConfigureAwait(false);
            await SafeAsync(platform.HideBadgeAsync, "hiding the badge").ConfigureAwait(false);
            lock (_gate)
            {
                if (_active == session)
                {
                    _active = null;
                }
            }

            log.Info(reason is null ? $"recorder ended: client #{session.Owner.Id} disconnected" : $"recorder stopped ({reason}, client #{session.Owner.Id})");

            if (flush && !session.Life.IsCancellationRequested)
            {
                await FlushFieldAsync(session, session.Life.Token).ConfigureAwait(false);
                session.Generate.Writer.TryComplete();
                await Task.WhenAny(session.GenerateLoop, Task.Delay(StopDrainBudget)).ConfigureAwait(false);
            }

            session.Generate.Writer.TryComplete();
            if (reason is not null && !session.Life.IsCancellationRequested)
            {
                Notify(session, c => c.NotifyStateAsync(new RecorderStateNotification { State = RecorderState.Stopped, Reason = reason }));
                session.Notifications.Writer.TryComplete();
                await Task.WhenAny(session.NotifyLoop, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            log.Error($"recorder: ending the recording failed: {ex.GetType().Name}");
        }
        finally
        {
            session.Notifications.Writer.TryComplete();
            await session.Life.CancelAsync().ConfigureAwait(false);
            // Only now may picks and executed actions start: the last field was read without an action changing it meanwhile.
            ReleaseExclusion(session);
            session.Ended.TrySetResult(session.Snapshot());
        }

        return await session.Ended.Task.ConfigureAwait(false);
    }

    private async Task StartRunAsync(RecorderSession session)
    {
        var input = await platform.StartInputAsync().ConfigureAwait(false);
        var run = new InputRun(input);
        session.Run = run;
        session.Held = KeyModifiers.None;
        session.ShiftDown = session.CtrlDown = session.AltDown = session.WinDown = false;
        run.Loops = Task.WhenAll(RunHoverLoopAsync(session, run), RunEventLoopAsync(session, run));
    }

    /// <summary>Longest time the input that arrived before a pause or stop is still processed (the hooks are already out).</summary>
    internal TimeSpan DrainBudget { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Removes the hooks of the current run (first, invariant 4a), then lets its loops process the input that arrived before
    /// (<paramref name="drain"/>, bounded) or cancels them at once (owner gone).
    /// </summary>
    private async Task StopRunAsync(RecorderSession session, bool drain = true)
    {
        if (session.Run is not { } run)
        {
            return;
        }

        session.Run = null;
        await SafeAsync(() => run.Input.StopAsync(), "removing the hooks").ConfigureAwait(false);
        if (drain && !session.Life.IsCancellationRequested)
        {
            await Task.WhenAny(run.Loops, Task.Delay(DrainBudget)).ConfigureAwait(false);
        }

        await run.Cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await run.Loops.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"recorder: an input loop failed: {ex.GetType().Name}");
        }

        run.Cts.Dispose();
    }

    private async Task SafeAsync(Func<Task> action, string what)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"recorder: {what} failed: {ex.GetType().Name}");
        }
    }

    // ---------------------------------------------------------------- notifications and steps

    /// <summary>Queues a notification to the owner; they go out in order. A failed send ends the recording (owner unreachable).</summary>
    private static void Notify(RecorderSession session, Func<IRecorderClient, Task> send) => session.Notifications.Writer.TryWrite(send);

    /// <summary>Waits (bounded) until the notifications queued so far have been sent.</summary>
    private static async Task DeliveredAsync(RecorderSession session)
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Notifications.Writer.TryWrite(_ =>
            {
                sent.TrySetResult();
                return Task.CompletedTask;
            }))
        {
            return;
        }

        await Task.WhenAny(sent.Task, session.NotifyLoop, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
    }

    private async Task RunNotificationsAsync(RecorderSession session)
    {
        await Task.Yield();
        try
        {
            await foreach (var send in session.Notifications.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    await send(session.Owner).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    log.Warn($"recorder: client #{session.Owner.Id} unreachable ({ex.GetType().Name}); ending the recording");
                    _ = FinishAsync(session, flush: false, reason: null);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            log.Error($"recorder: notification loop failed: {ex.GetType().Name}");
        }
    }

    private RecordedStep? AddStep(RecorderSession session, RecordedStep step, RecTarget? target)
    {
        var added = session.Add(step, ProtocolLimits.MaxRecordedSteps, s => Notify(session, c => c.NotifyStepAsync(s)));
        if (added is null)
        {
            if (!session.LimitReported)
            {
                session.LimitReported = true;
                log.Warn($"recorder: {ProtocolLimits.MaxRecordedSteps} steps reached; further input is not recorded");
            }

            return null;
        }

        if (target is not null)
        {
            session.Generate.Writer.TryWrite((added.Id, target));
        }

        return added;
    }

    private void UpdateStep(RecorderSession session, int id, Func<RecordedStep, RecordedStep> change)
    {
        session.Update(id, change, s => Notify(session, c => c.NotifyStepUpdatedAsync(s)));
    }

    private static RecordedStep NewStep(RecordedStepKind kind, RecTarget? target) => new()
    {
        Id = 0,
        Kind = kind,
        ElementId = target?.Node.ElementId,
        Target = target?.Node,
        Warnings = target is null ? [WarningNoTarget] : [],
    };

    private static IReadOnlyList<string> With(IReadOnlyList<string> warnings, string warning) =>
        warnings.Contains(warning) ? warnings : [.. warnings, warning];

    // ---------------------------------------------------------------- selectors

    private async Task RunGeneratorAsync(RecorderSession session)
    {
        await Task.Yield();
        try
        {
            await foreach (var (stepId, target) in session.Generate.Reader.ReadAllAsync(session.Life.Token).ConfigureAwait(false))
            {
                await GenerateAsync(session, stepId, target).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (session.Life.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Error($"recorder: selector queue failed: {ex.GetType().Name}");
        }
    }

    private async Task GenerateAsync(RecorderSession session, int stepId, RecTarget target)
    {
        string? selector = null;
        bool? unique = null;
        bool? unverified = null;
        IReadOnlyList<string>? alternatives = null;
        string? warning = null;
        if (selectors is not null)
        {
            try
            {
                var result = await selectors.GenerateAsync(target.Node.ElementId, GenerateBudget, session.Life.Token, webAlternative: true).ConfigureAwait(false);
                selector = result.Text;
                unique = result.Unique;
                alternatives = result.Alternatives;
                // Web content: the unique selector of the stitching web driver – CDP, else the browser extension (S29b) – is preferred
                // over UIA's (SPEC-PHASE5 §6.3, SPEC-PHASE6 §10; its profile puts attr.data-testid first).
                if (string.Equals(target.Node.Tech, elements.Drivers.DefaultTech, StringComparison.OrdinalIgnoreCase)
                    && result.Alternatives.FirstOrDefault(IsWebSelector) is { } web)
                {
                    selector = web;
                    unique = true;
                    alternatives = [result.Text, .. result.Alternatives.Where(a => a != web)];
                }

                warning = unique == true ? null : WarningNotUnique;
            }
            catch (OperationCanceledException) when (session.Life.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Stale, unaddressable or too slow: the selector comes from the saved chain and is marked unverified.
                log.Info($"recorder: selector of step {stepId} not generated ({ex.GetType().Name}); using the saved ancestors");
                selector = await FromChainAsync(target).ConfigureAwait(false);
                unverified = selector is null ? null : true;
                warning = selector is null ? WarningNoSelector : WarningUnverified;
            }
        }
        else
        {
            selector = await FromChainAsync(target).ConfigureAwait(false);
            unverified = selector is null ? null : true;
            warning = selector is null ? WarningNoSelector : WarningUnverified;
        }

        UpdateStep(session, stepId, s => s with
        {
            Selector = selector,
            Unique = unique,
            Unverified = unverified,
            Alternatives = alternatives is { Count: > 0 } ? alternatives : null,
            Warnings = warning is null ? s.Warnings : With(s.Warnings, warning),
        });
    }

    /// <summary>
    /// A selector whose target segment belongs to a web driver (<c>cdp</c> or <c>web</c>, the generator's web alternative). Parsed, not
    /// searched as text: a UIA name containing <c>web::</c> must not count (S29b review).
    /// </summary>
    internal static bool IsWebSelector(string selector) =>
        SelectorParser.Parse(selector).Ast is { Steps.Count: > 0 } ast
        && ast.Steps[^1].Segment.Tech is { } tech
        && (string.Equals(tech, "cdp", StringComparison.OrdinalIgnoreCase) || string.Equals(tech, "web", StringComparison.OrdinalIgnoreCase));

    private async Task<string?> FromChainAsync(RecTarget target)
    {
        try
        {
            var path = await target.Path.WaitAsync(GenerateBudget).ConfigureAwait(false);
            return RecorderTargets.FromChain(path, target.Node, elements.Drivers);
        }
        catch (Exception)
        {
            return RecorderTargets.FromChain([], target.Node, elements.Drivers);
        }
    }

    // ---------------------------------------------------------------- targets

    private RecTarget Target(LocatedNode located, RecorderSession session)
    {
        var path = GetPathAsync(located.Node.ElementId, session.Life.Token);
        return new RecTarget(located.Node, located.IdentityKey, path);
    }

    private async Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(GenerateBudget);
        try
        {
            return await elements.GetPathAsync(elementId, TreeView.Control, budget.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return [];
        }
    }

    private async Task<LocatedNode?> HitTestAsync(RecorderSession session, int x, int y, CancellationToken cancellationToken)
    {
        try
        {
            return session.PreferTech is null
                ? await elements.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false)
                : await elements.FromPointAsync(x, y, session.PreferTech, strict: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log.Info($"recorder: hit test at {x},{y} failed ({ex.GetType().Name})");
            return null;
        }
    }

    /// <summary>The hovered element if it is fresh and close enough, else an immediate hit test (SPEC-PHASE5 §6.3).</summary>
    private async Task<RecTarget?> ResolveAtAsync(RecorderSession session, int x, int y, long timeMs, CancellationToken cancellationToken)
    {
        if (session.Hover is { } hover && Age(timeMs, hover.TimeMs) <= HoverMaxAgeMs
            && Math.Abs(hover.X - x) <= HoverMaxDistance && Math.Abs(hover.Y - y) <= HoverMaxDistance)
        {
            return hover.Target;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(LookupBudget);
        var located = await HitTestAsync(session, x, y, budget.Token).ConfigureAwait(false);
        return located is null ? null : Target(located, session);
    }

    private async Task<RecTarget?> FocusedAsync(RecorderSession session, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(LookupBudget);
        try
        {
            return await elements.FocusedAsync(budget.Token).ConfigureAwait(false) is { } located ? Target(located, session) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log.Info($"recorder: focus query failed ({ex.GetType().Name})");
            return null;
        }
    }

    /// <summary>The classification of a target, started once per identity (at the click or focus change).</summary>
    private Task<TargetClass> ClassOf(RecorderSession session, RecTarget target)
    {
        if (!session.Classes.TryGetValue(target.Identity, out var task) || task.IsFaulted || task.IsCanceled)
        {
            task = targets.ClassifyAsync(target.Node.ElementId, session.Life.Token);
            session.Classes[target.Identity] = task;
        }

        return task;
    }

    private static async Task<TargetClass> WithinAsync(Task<TargetClass> classification, TimeSpan budget)
    {
        try
        {
            return await classification.WaitAsync(budget).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return TargetClass.Unclassified; // not classified in time: no text (SPEC-PHASE5 §6.4)
        }
    }

    /// <summary>Milliseconds between two hook timestamps (they wrap after 49.7 days).</summary>
    internal static long Age(long now, long then) => (uint)(now - then);

    // ---------------------------------------------------------------- loops

    private async Task RunHoverLoopAsync(RecorderSession session, InputRun run)
    {
        var ct = run.Cts.Token;
        var sinceLastQuery = Stopwatch.StartNew();
        try
        {
            while (await run.Input.Moves.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                var wait = HoverInterval - sinceLastQuery.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                if (!run.Input.Moves.TryRead(out var move))
                {
                    continue;
                }

                sinceLastQuery.Restart();
                await HoverLatestAsync(session, run, move, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Warn($"recorder: hover loop failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Hover at <paramref name="move"/>, dropping a slow hit test once a newer position waits (as the picker, S8).</summary>
    private async Task HoverLatestAsync(RecorderSession session, InputRun run, RecorderInputEvent move, CancellationToken ct)
    {
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var hit = HitTestAsync(session, move.X, move.Y, lookup.Token);
        var slow = Stopwatch.StartNew();
        while (!hit.IsCompleted)
        {
            if (slow.Elapsed >= SlowLookup && run.Input.Moves.TryPeek(out _))
            {
                await lookup.CancelAsync().ConfigureAwait(false);
                try
                {
                    await hit.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                return;
            }

            await Task.WhenAny(hit, Task.Delay(TimeSpan.FromMilliseconds(20), ct)).ConfigureAwait(false);
        }

        if (await hit.ConfigureAwait(false) is { } located)
        {
            var previous = session.Hover;
            var target = previous is not null && previous.Target.Identity == located.IdentityKey ? previous.Target : Target(located, session);
            session.Hover = new HoverHit(target, move.X, move.Y, move.TimeMs);
        }
    }

    private async Task RunEventLoopAsync(RecorderSession session, InputRun run)
    {
        var ct = run.Cts.Token;
        try
        {
            await foreach (var input in run.Input.Events.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    switch (input.Kind)
                    {
                        case RecorderInputKind.MouseDown:
                            await OnMouseDownAsync(session, input, ct).ConfigureAwait(false);
                            break;
                        case RecorderInputKind.MouseUp:
                            OnMouseUp(session, input);
                            break;
                        case RecorderInputKind.KeyDown:
                            await OnKeyDownAsync(session, input, ct).ConfigureAwait(false);
                            break;
                        case RecorderInputKind.KeyUp:
                            OnKeyUp(session, input);
                            break;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // One input lost, never the recording; the message carries no input (invariant 19).
                    log.Warn($"recorder: {input.Kind} not recorded ({ex.GetType().Name})");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            log.Error($"recorder: event loop failed: {ex.GetType().Name}");
        }
    }
}
