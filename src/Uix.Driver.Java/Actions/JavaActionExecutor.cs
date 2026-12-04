using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Java.Actions;

/// <summary>
/// Semantic Java actions (S21b, SPEC-PHASE4 §5, §6.4) behind <c>IJabApi</c> on the bridge's call thread: <c>doAccessibleActions</c>
/// with the element's first (localized) action, <c>setTextContents</c>, <c>add/clearAccessibleSelectionFromContext</c>,
/// <c>requestFocus</c>. A call that does not return within 1 s (a modal dialog blocks the whole bridge, probe P5) is reported as
/// <c>dispatched</c> with <c>TargetBusy</c>; the bridge is busy until it returns. Exists only in a daemon with actions (invariant 8).
/// </summary>
public sealed class JavaActionExecutor : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";

    private readonly JavaDriver _driver;
    private readonly Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? _deadCaptionPoints;
    private readonly TimeSpan _prepareTimeout;
    private readonly TimeSpan _returnDeadline;
    private readonly TimeSpan _verifyDeadline;

    /// <param name="deadCaptionPoints">Dead caption points of a top-level window for hardware keyboard activation (UIA knows them, D1).</param>
    public JavaActionExecutor(
        JavaDriver driver, Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? deadCaptionPoints = null, TimeSpan? prepareTimeout = null,
        TimeSpan? returnDeadline = null, TimeSpan? verifyDeadline = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _deadCaptionPoints = deadCaptionPoints;
        _prepareTimeout = prepareTimeout ?? TimeSpan.FromSeconds(5);
        _returnDeadline = returnDeadline ?? TimeSpan.FromSeconds(1);
        _verifyDeadline = verifyDeadline ?? TimeSpan.FromSeconds(2);
    }

    public string Tech => JavaDriver.TechName;

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        var outcome = await RunAsync(JavaActionableDriver.Handle(node), (target, gate) => JavaActionWork.Execute(target, request, gate), cancellationToken)
            .ConfigureAwait(false);
        if (outcome.Dispatched)
        {
            return new ActionExecution(Dispatched: true, Warnings: [TargetBusy]);
        }

        return outcome.Result switch
        {
            JavaVerification.Passed when outcome.Completed => new ActionExecution(Verified: true),
            JavaVerification.Failed when outcome.Completed => new ActionExecution(Verified: false, Warnings: [VerifyMismatch]),
            _ => new ActionExecution(),
        };
    }

    /// <summary>The bridge cannot scroll (no <c>scrollRectToVisible</c>): the element must already be showing.</summary>
    public ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        var outcome = await RunAsync(
            JavaActionableDriver.Handle(node), (target, gate) => JavaActionWork.Execute(target, new ActionRequest { Kind = ActionKind.Focus }, gate),
            cancellationToken).ConfigureAwait(false);
        return outcome is { Completed: true, Result: JavaVerification.Passed };
    }

    public async ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) =>
        await _driver.ReadTextAsync(JavaActionableDriver.Handle(node), cancellationToken).ConfigureAwait(false);

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        _deadCaptionPoints?.Invoke(topLevelWindow, cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<ActionPoint>>([]);

    private async Task<ActionWorkerOutcome<JavaVerification>> RunAsync(
        JavaHandle handle, Func<JavaActionTarget, DispatchGate, JavaVerification> work, CancellationToken cancellationToken) =>
        await _driver.ActAsync(handle, (target, gate) =>
        {
            try
            {
                return work(target, gate);
            }
            catch (Exception ex) when (Translate(ex, gate.HasBegun) is { } translated)
            {
                throw translated;
            }
        }, _prepareTimeout, _returnDeadline, _verifyDeadline, cancellationToken).ConfigureAwait(false);

    private static Exception? Translate(Exception ex, bool dispatched) => ex switch
    {
        ActionNotActionableException or ActionFailedException or OperationCanceledException or ElementStaleException or ElementAccessDeniedException
            or TimeoutException or Jab.JabAbandonedException => null,
        NotSupportedException when !dispatched => new ActionNotActionableException("unsupported", ex.Message, TimeSpan.Zero, 1),
        _ => new ActionFailedException("driverError", $"The Java action failed: {ex.GetType().Name}.", dispatched, ex),
    };
}

/// <summary>Result of the check after a Java action.</summary>
internal enum JavaVerification
{
    None,
    Passed,
    Failed,
}
