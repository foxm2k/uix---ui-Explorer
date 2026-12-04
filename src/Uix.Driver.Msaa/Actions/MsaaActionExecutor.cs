using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Msaa.Actions;

/// <summary>
/// Semantic MSAA actions (S21b, SPEC-PHASE4 §5, §6.3): <c>accDoDefaultAction</c> (click, invoke), <c>put_accValue</c> (type),
/// <c>accSelect</c> (select, focus) – on the STA lane of the element's process, the apartment that owns its references (CLAUDE.md
/// invariants 3, 15). A call that does not return within 1 s (e.g. a default action that shows a modal dialog) is reported as
/// <c>dispatched</c> with <c>TargetBusy</c>; the lane goes on with a fresh worker. Exists only in a daemon with actions (invariant 8).
/// </summary>
public sealed class MsaaActionExecutor : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";

    private readonly MsaaDriver _driver;
    private readonly Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? _deadCaptionPoints;
    private readonly TimeSpan _prepareTimeout;
    private readonly TimeSpan _returnDeadline;
    private readonly TimeSpan _verifyDeadline;

    /// <param name="deadCaptionPoints">Dead caption points of a top-level window for hardware keyboard activation (UIA knows them, D1).</param>
    public MsaaActionExecutor(
        MsaaDriver driver, Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? deadCaptionPoints = null, TimeSpan? prepareTimeout = null,
        TimeSpan? returnDeadline = null, TimeSpan? verifyDeadline = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _deadCaptionPoints = deadCaptionPoints;
        _prepareTimeout = prepareTimeout ?? TimeSpan.FromSeconds(5);
        _returnDeadline = returnDeadline ?? TimeSpan.FromSeconds(1);
        _verifyDeadline = verifyDeadline ?? TimeSpan.FromSeconds(2);
    }

    public string Tech => MsaaDriver.TechName;

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        var handle = MsaaActionableDriver.Handle(node);
        var maxChildren = _driver.Options.MaxChildren;
        var outcome = await RunAsync(handle, (target, gate) => MsaaActionWork.Execute(target, request, maxChildren, gate), cancellationToken).ConfigureAwait(false);
        if (outcome.Dispatched)
        {
            return new ActionExecution(Dispatched: true, Warnings: [TargetBusy]);
        }

        return outcome.Result switch
        {
            MsaaVerification.Passed when outcome.Completed => new ActionExecution(Verified: true),
            MsaaVerification.Failed when outcome.Completed => new ActionExecution(Verified: false, Warnings: [VerifyMismatch]),
            _ => new ActionExecution(),
        };
    }

    /// <summary>MSAA has no scrolling (IA2 <c>scrollTo</c> stays unused): the element must already be in view.</summary>
    public ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        var outcome = await RunAsync(
            MsaaActionableDriver.Handle(node), (target, gate) => MsaaActionWork.Execute(target, new ActionRequest { Kind = ActionKind.Focus }, 0, gate),
            cancellationToken).ConfigureAwait(false);
        return outcome is { Completed: true, Result: MsaaVerification.Passed };
    }

    public async ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) =>
        await _driver.ReadValueAsync(MsaaActionableDriver.Handle(node), cancellationToken).ConfigureAwait(false);

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        _deadCaptionPoints?.Invoke(topLevelWindow, cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<ActionPoint>>([]);

    private async Task<ActionWorkerOutcome<MsaaVerification>> RunAsync(
        MsaaHandle handle, Func<MsaaActionTarget, DispatchGate, MsaaVerification> work, CancellationToken cancellationToken) =>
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
            or TimeoutException => null,
        MsaaComException com when !dispatched => MsaaErrors.ToException(com.HResult32, "action target"),
        _ => new ActionFailedException("driverError", $"The MSAA action failed: {ex.GetType().Name}.", dispatched, ex),
    };
}

/// <summary>Result of the check after an MSAA action.</summary>
internal enum MsaaVerification
{
    None,
    Passed,
    Failed,
}
