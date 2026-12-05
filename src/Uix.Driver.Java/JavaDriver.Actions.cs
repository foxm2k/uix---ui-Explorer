using Uix.Core.Drivers;
using Uix.Driver.Java.Jab;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Java;

/// <summary>
/// What the action pipeline needs to know about a Java element (S21b): role, states, the default action (first name of
/// <c>getAccessibleActions</c>, localized, probe P5) and the interfaces. Pure data for <c>JavaActionableDriver.StateFor</c>.
/// </summary>
/// <param name="Role">Uix role name (<c>push-button</c>, <c>password-text</c>, …).</param>
/// <param name="States">The English states (<c>enabled,focusable,showing,…</c>).</param>
/// <param name="TopLevelWindow">The Java top-level window (its process decides the policy).</param>
public sealed record JavaActionFacts(
    string Role,
    string States,
    NodeBounds? Bounds,
    string? DefaultAction,
    bool HasText,
    bool HasSelection,
    int ProcessId,
    long TopLevelWindow);

/// <summary>The element an action works on, inside the job on the call thread (the reference belongs to the object table).</summary>
internal sealed record JavaActionTarget(JabSession Session, int VmId, long Reference, JabContextInfo Raw)
{
    public string Role => JavaVocabulary.RoleName(Raw.RoleEnUs);

    public IReadOnlySet<string> States => JavaVocabulary.States(Raw.StatesEnUs);
}

public sealed partial class JavaDriver
{
    /// <summary>Role, states, default action and interfaces of an element (reads only, on the call thread).</summary>
    public async Task<JavaActionFacts> ReadActionFactsAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            throw new ArgumentException("The java driver root is no action target.", nameof(handle));
        }

        return await RunAsync(TargetOf(handle), s => ActionFacts(s, handle), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The element's text; <c>null</c> if it has none, cannot be read or is password text (never read, CLAUDE.md invariant 19).</summary>
    public async Task<string?> ReadTextAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return null;
        }

        return await RunAsync(TargetOf(handle), s =>
        {
            var target = ActionTarget(s, handle);
            return target.Raw.Text && !IsPasswordText(target.Role) ? s.Text(target.VmId, target.Reference, MaxActionText) : null;
        }, Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Longest text an action reads back (append, verification).</summary>
    internal const int MaxActionText = NativeJabApi.MaxBufferSize - 1;

    /// <summary>The longest text <c>setTextContents</c> takes without cutting it (review S21b: the package buffer holds 1024 chars).</summary>
    internal const int MaxSetText = NativeJabApi.MaxStringSize - 1;

    /// <summary>The Java role of password fields (sensitive, SPEC-PHASE4 §3.6).</summary>
    public static bool IsPasswordText(string role) => string.Equals(role, "password-text", StringComparison.Ordinal);

    /// <summary>
    /// Runs an action as one job on the bridge's call thread (CLAUDE.md invariant 3) in the phases of <see cref="ActionPhases"/>: until
    /// <see cref="DispatchGate.Begin"/> only reads (a timeout or cancellation then dispatches nothing). A dispatching call that does not
    /// return within <paramref name="returnDeadline"/> yields <c>Dispatched = true</c>; the watchdog marks the bridge busy meanwhile (all
    /// Java calls fail with <see cref="TimeoutException"/> until the call returns, S17), other drivers are unaffected. The job's
    /// references are released when it ends, also when it was abandoned (invariant 15).
    /// </summary>
    internal async Task<ActionWorkerOutcome<T>> ActAsync<T>(
        JavaHandle handle, Func<JavaActionTarget, DispatchGate, T> work, TimeSpan prepareTimeout, TimeSpan returnDeadline, TimeSpan verifyDeadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(work);
        var bridge = await BridgeAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new TimeoutException($"The Java Access Bridge is not available: {Availability.Reason}");
        var gate = new DispatchGate();
        var done = bridge.InvokeAsync(
            TargetOf(handle),
            s =>
            {
                try
                {
                    return work(ActionTarget(s, handle), gate);
                }
                finally
                {
                    gate.End();
                }
            },
            prepareTimeout + returnDeadline + verifyDeadline,
            CancellationToken.None); // before the dispatch the gate decides; after it nothing is cancelled (invariant 17)
        return await ActionPhases.AwaitAsync(gate, done, prepareTimeout, returnDeadline, verifyDeadline, onLateReturn: null, cancellationToken)
            .ConfigureAwait(false);
    }

    private JavaActionTarget ActionTarget(JabSession s, JavaHandle handle)
    {
        var (vm, reference, known) = Resolve(handle);
        var raw = s.Info(vm, reference) ?? throw Gone(handle);
        CheckAttached(handle, known, raw);
        return new JavaActionTarget(s, vm, reference, raw);
    }

    private JavaActionFacts ActionFacts(JabSession s, JavaHandle handle)
    {
        var (vm, reference, known) = Resolve(handle);
        var raw = s.Info(vm, reference) ?? throw Gone(handle);
        CheckAttached(handle, known, raw);
        var info = ReadInfo(s, vm, reference, known.Window, known.PathKey, raw, virtualName: false);
        var action = raw.Action ? s.Actions(vm, reference).FirstOrDefault(a => a.Length > 0) : null;
        return new JavaActionFacts(info.Role, raw.StatesEnUs, info.IsShowing ? info.Bounds : null, action, raw.Text, raw.Selection, info.ProcessId, known.Window);
    }
}
