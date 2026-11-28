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
/// </summary>
/// <param name="selectors">Generates the selector of <c>picker.picked</c>; <c>null</c> = no selector (tests).</param>
public sealed class PickerService(IPickerPlatform platform, IElementService elements, IDaemonLog log, SelectorService? selectors = null)
    : IAsyncDisposable
{
    /// <summary>Minimum interval between two hover lookups (~60 Hz).</summary>
    public static readonly TimeSpan HoverInterval = TimeSpan.FromMilliseconds(16);

    private readonly Lock _gate = new();
    private Session? _active;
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

    public async Task StartAsync(IPickerClient owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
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

            session = _active = new Session(owner);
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
        string? lastIdentity = null;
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

                sinceLastQuery.Restart();
                var located = await LocateAsync(move.X, move.Y, ct).ConfigureAwait(false);
                if (located is null || located.IdentityKey == lastIdentity)
                {
                    continue;
                }

                lastIdentity = located.IdentityKey;
                await ShowAsync(located.Node).ConfigureAwait(false);
                if (!await TryNotifyAsync(session, c => c.NotifyHoverAsync(located.Node)).ConfigureAwait(false))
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

                    case PickerInputKind.Click:
                        var located = await LocateAsync(input.X, input.Y, ct).ConfigureAwait(false);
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

    private async Task<LocatedNode?> LocateAsync(int x, int y, CancellationToken ct)
    {
        try
        {
            return await elements.FromPointAsync(x, y, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            log.Warn($"picker: element lookup at {x},{y} timed out ({ex.Message})");
            return null;
        }
    }

    private async Task<IReadOnlyList<NodeSummary>> TryGetPathAsync(NodeSummary node)
    {
        try
        {
            return await elements.GetPathAsync(node.ElementId, TreeView.Control, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"picker: path of the picked element could not be resolved ({ex.GetType().Name}: {ex.Message})");
            return [];
        }
    }

    /// <summary>Selector for the picked element within a short budget; failures only cost the selector, never the pick.</summary>
    private async Task<SelectorGenerateResult?> TryGenerateAsync(NodeSummary node)
    {
        if (selectors is null)
        {
            return null;
        }

        try
        {
            return await selectors.GenerateAsync(node.ElementId, TimeSpan.FromMilliseconds(ProtocolLimits.PickerGenerateTimeoutMs), CancellationToken.None)
                .ConfigureAwait(false);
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
            }
        }

        log.Info($"picker ended (client #{session.Owner.Id}): {outcome.Describe()}");

        try
        {
            switch (outcome.Kind)
            {
                case OutcomeKind.Picked:
                    // The path is resolved only now, after hooks and overlay are gone (teardown first).
                    var ancestors = await TryGetPathAsync(outcome.Node!).ConfigureAwait(false);
                    var generated = await TryGenerateAsync(outcome.Node!).ConfigureAwait(false);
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
        public IPickerClient Owner { get; } = owner;

        public CancellationTokenSource Cts { get; } = new();

        public TaskCompletionSource InputReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IPickerInput? Input { get; set; }

        public Task? Loop { get; set; }

        public bool Finishing { get; set; }
    }
}
