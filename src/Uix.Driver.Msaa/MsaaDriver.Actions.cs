using Uix.Core.Drivers;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Msaa;

/// <summary>
/// What the action pipeline needs to know about an MSAA element (S21b): a snapshot of its role and state plus the default action and
/// whether its value can be read. Pure data, mapped to <c>ActionTargetState</c> by <c>MsaaActionableDriver.StateFor</c>.
/// </summary>
/// <param name="DefaultAction">The (localized) name from <c>get_accDefaultAction</c>; <c>null</c> = none.</param>
/// <param name="ValueReadable"><c>get_accValue</c> succeeded (never asked for a protected field).</param>
/// <param name="TopLevelWindow">Root window of the element's window (its process decides the policy).</param>
/// <param name="IsSimple">A simple element (child id of its parent object).</param>
public sealed record MsaaActionFacts(
    string Role,
    int RoleValue,
    int State,
    NodeBounds? Bounds,
    string? DefaultAction,
    bool ValueReadable,
    int ProcessId,
    long TopLevelWindow,
    bool IsSimple);

/// <summary>The element an action works on, inside the lane call: the call (owns temporary references) and the object.</summary>
/// <param name="Object">The <c>IAccessible</c> pointer (for a simple element: its parent object; address it with the child id).</param>
internal sealed record MsaaActionTarget(MsaaCall Call, nint Object, MsaaElementInfo Info)
{
    public int ChildId => Info.Path.ChildId;
}

public sealed partial class MsaaDriver
{
    /// <summary>Role, state, default action and value readability of an element, read on its lane (getters only).</summary>
    public async Task<MsaaActionFacts> ReadActionFactsAsync(MsaaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            throw new ArgumentException("The msaa driver root is no action target.", nameof(handle));
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => ActionFacts(call, handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The element's value (<c>get_accValue</c>); <c>null</c> if it cannot be read or the field is protected (never read then).</summary>
    public async Task<string?> ReadValueAsync(MsaaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return null;
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => ValueOf(call, handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Runs an action on the element's STA lane (CLAUDE.md invariant 3; the object belongs to that apartment, invariant 15) in the
    /// phases of <see cref="WorkerPool{TContext}.InvokeActionAsync{T}"/>: a call that does not return within
    /// <paramref name="returnDeadline"/> is <c>Dispatched</c> and the lane continues on a fresh worker (the element's handle is
    /// resolved there again through its structural path). A hung window fails before anything is dispatched (<see cref="TimeoutException"/>).
    /// </summary>
    internal async Task<ActionWorkerOutcome<T>> ActAsync<T>(
        MsaaHandle handle, Func<MsaaActionTarget, DispatchGate, T> work, TimeSpan prepareTimeout, TimeSpan returnDeadline, TimeSpan verifyDeadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var window = handle.Path?.Window ?? throw new ArgumentException("The msaa driver root is no action target.", nameof(handle));
        var response = await Task.Run(() => WindowProbe.Ping((nint)window, Options.PingTimeout), cancellationToken).ConfigureAwait(false);
        if (response == WindowResponse.NotResponding)
        {
            throw new TimeoutException($"The window 0x{window:X} does not respond to messages (hung application); nothing was done.");
        }

        if (response == WindowResponse.Gone)
        {
            throw new ElementStaleException("The window of the MSAA element was closed. Query the tree again.");
        }

        var lane = WorkerLane.ForProcess(handle.ProcessId);
        return await _pool.Value.InvokeActionAsync(lane, (ctx, gate) => ActOnLane(ctx, lane, handle, work, gate), prepareTimeout, returnDeadline,
            verifyDeadline, cancellationToken).ConfigureAwait(false);
    }
}
