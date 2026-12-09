using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Sap.Actions;

/// <summary>
/// Semantic SAP actions (S30b, SPEC-PHASE6 §11.8): <c>Press</c>, <c>Select</c>, <c>Selected</c>, <c>SetFocus</c>, <c>Text</c>, <c>Key</c>,
/// grid <c>SetCurrentCell</c>/<c>SelectedRows</c> and <c>SendVKey</c> for one named key on a window – on the STA lane of the SAP process,
/// each under a <see cref="SapActionGrant"/> for exactly this action (CLAUDE.md invariants 3, 8, 26). A call that does not return within
/// 1 s (a server round trip) is reported as <c>dispatched</c> with <c>TargetBusy</c>. Exists only in a daemon with actions.
/// </summary>
public sealed class SapActionExecutor : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";

    private readonly SapDriver _driver;
    private readonly Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? _deadCaptionPoints;
    private readonly TimeSpan _prepareTimeout;
    private readonly TimeSpan _returnDeadline;
    private readonly TimeSpan _verifyDeadline;

    /// <param name="deadCaptionPoints">Dead caption points of a top-level window for hardware keyboard activation (UIA knows them, D1).</param>
    public SapActionExecutor(
        SapDriver driver, Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? deadCaptionPoints = null, TimeSpan? prepareTimeout = null,
        TimeSpan? returnDeadline = null, TimeSpan? verifyDeadline = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _deadCaptionPoints = deadCaptionPoints;
        _prepareTimeout = prepareTimeout ?? TimeSpan.FromSeconds(5);
        _returnDeadline = returnDeadline ?? TimeSpan.FromSeconds(1);
        _verifyDeadline = verifyDeadline ?? TimeSpan.FromSeconds(2);
    }

    public string Tech => SapDriver.TechName;

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        var command = CommandFor(request, plan.Method);
        var outcome = await RunAsync(SapActionableDriver.Handle(node), command, cancellationToken).ConfigureAwait(false);
        if (outcome.Dispatched)
        {
            return new ActionExecution(Dispatched: true, Warnings: [TargetBusy]);
        }

        return outcome.Result switch
        {
            SapVerification.Passed when outcome.Completed => new ActionExecution(Verified: true),
            SapVerification.Failed when outcome.Completed => new ActionExecution(Verified: false, Warnings: [VerifyMismatch]),
            _ => new ActionExecution(),
        };
    }

    /// <summary>The executor's command for a planned semantic method (pure, unit-tested).</summary>
    public static SapActionCommand CommandFor(ActionRequest request, string method)
    {
        ArgumentNullException.ThrowIfNull(request);
        return method switch
        {
            SapActionMethods.SetText => new SapActionCommand(method, Text: request.Text ?? "", Append: !request.Replace, Sensitive: request.Sensitive),
            SapActionMethods.SetSelected => new SapActionCommand(method, Selected: request.Kind == ActionKind.Select ? true : null),
            SapActionMethods.SetKey => new SapActionCommand(method, KeyText: request.ItemText, KeyNth: request.ItemNth),
            SapActionMethods.SelectRows => new SapActionCommand(method, Additive: request.Additive),
            SapActionMethods.SendVKey => new SapActionCommand(method, VKey: SapVirtualKeys.Of(request.Keys) ?? -1),
            SapActionMethods.Press or SapActionMethods.Select or SapActionMethods.SetFocus or SapActionMethods.SetCurrentCell => new SapActionCommand(method),
            _ => throw new ActionNotActionableException("unsupported", $"'{method}' is no semantic SAP method.", TimeSpan.Zero, 1),
        };
    }

    /// <summary>SAP is never scrolled by Uix (a state change; grids load rows from the server): the element must already be in view.</summary>
    public ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        // SetFocus for every element: the lane makes it SetCurrentCell for a grid cell and SetFocus of the cell component in a table control.
        var outcome = await RunAsync(SapActionableDriver.Handle(node), new SapActionCommand(SapActionMethods.SetFocus), cancellationToken).ConfigureAwait(false);
        return outcome is { Completed: true };
    }

    /// <summary>The field's text (never called for sensitive targets; the driver refuses a password field anyway).</summary>
    public async ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) =>
        await _driver.ReadValueAsync(SapActionableDriver.Handle(node), cancellationToken).ConfigureAwait(false);

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        _deadCaptionPoints?.Invoke(topLevelWindow, cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<ActionPoint>>([]);

    private async Task<ActionWorkerOutcome<SapVerification>> RunAsync(SapHandle handle, SapActionCommand command, CancellationToken cancellationToken)
    {
        var grant = new SapActionGrant();
        try
        {
            return await _driver.ActAsync(handle, command, grant, _prepareTimeout, _returnDeadline, _verifyDeadline, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (Translate(ex) is { } translated)
        {
            throw translated;
        }
        finally
        {
            // The grant covers this action only: revoked here, a worker abandoned before its dispatch can no longer use it (EnsureCanAct).
            grant.Revoke();
        }
    }

    private static Exception? Translate(Exception ex) => ex switch
    {
        ActionNotActionableException or ActionFailedException or OperationCanceledException or ElementStaleException or ElementAccessDeniedException
            or TimeoutException => null,
        _ => new ActionFailedException("driverError", $"The SAP action failed: {ex.GetType().Name}.", partial: false, ex),
    };
}
