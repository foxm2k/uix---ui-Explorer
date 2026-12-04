using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Uia;

/// <summary>
/// MSAA <c>accDoDefaultAction</c> on a window's client object (<c>OBJID_CLIENT</c>, <c>CHILDID_SELF</c>); runs on the calling STA
/// thread. Supplied by the composition root (oleacc lives in the MSAA driver), so the UIA driver's read path never calls MSAA.
/// </summary>
/// <param name="beforeDispatch">Called right before the call that changes the target (after the checks that change nothing).</param>
/// <exception cref="NotSupportedException">The window has no accessible object or no default action (nothing was done).</exception>
public delegate void WindowDefaultAction(nint windowHandle, Action beforeDispatch);

/// <summary>
/// Semantic UIA actions (SPEC-PHASE4 §5, §6.1): <c>Invoke</c>, <c>Toggle</c>, <c>SelectionItem</c>, <c>ExpandCollapse</c>,
/// <c>LegacyIAccessible.DoDefaultAction</c>, <c>Value.SetValue</c>, <c>SetFocus</c>, item selection in containers (with
/// <c>ItemContainer</c>, <c>VirtualizedItem.Realize</c> and <c>ScrollItem</c>) – without moving the mouse and without the foreground.
/// Each action runs on its own MTA thread (<see cref="ActionWorkers"/>), never on a UIA lane: a call that does not return within
/// 1 s (e.g. an <c>Invoke</c> that opens a modal dialog in WinForms, probe P2) is reported as dispatched. The MSAA default action
/// for WinForms controls with an own window (<c>uia.msaaDefaultAction</c>, D2) runs on its own STA thread.
/// Exists only in a daemon with actions (CLAUDE.md invariant 8).
/// </summary>
public sealed class UiaActionExecutor : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";

    private const int UiaElementNotEnabled = unchecked((int)0x80040200);
    private const int UiaInvalidOperation = unchecked((int)0x80131509);
    private const int UiaNoClickablePoint = unchecked((int)0x80040202);

    private readonly UiaDriver _driver;
    private readonly WindowDefaultAction? _windowDefaultAction;
    private readonly ActionWorkers _workers;
    private readonly TimeSpan _prepareTimeout;
    private readonly TimeSpan? _readTimeout;

    public UiaActionExecutor(UiaDriver driver, WindowDefaultAction? windowDefaultAction = null, ActionWorkers? workers = null, TimeSpan? prepareTimeout = null, TimeSpan? readTimeout = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _windowDefaultAction = windowDefaultAction;
        _workers = workers ?? new ActionWorkers();
        _prepareTimeout = prepareTimeout ?? TimeSpan.FromSeconds(5);
        _readTimeout = readTimeout;
    }

    public string Tech => UiaDriver.TechName;

    /// <summary>Worker threads of earlier actions that have not returned yet (diagnostics, tests).</summary>
    public int OutstandingWorkers => _workers.Outstanding;

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        var handle = Handle(node);
        if (plan.Method == "uia.msaaDefaultAction")
        {
            if (_windowDefaultAction is not { } defaultAction || handle.WindowHandle == 0)
            {
                throw new ActionNotActionableException("unsupported", "The MSAA default action is not available for this element.", TimeSpan.Zero, 1);
            }

            var window = handle.WindowHandle;
            return ToExecution(await RunAsync(ApartmentState.STA, "Uix.ActionSta", gate =>
            {
                // The checks (accessible object, default action present) run before Begin: failing there dispatched nothing.
                try
                {
                    defaultAction(window, gate.Begin);
                }
                finally
                {
                    gate.End();
                }

                return Verification.None;
            }, cancellationToken).ConfigureAwait(false));
        }

        return ToExecution(await RunAsync(ApartmentState.MTA, "Uix.ActionMta", gate => Execute(handle.Element, request, plan, gate), cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken)
    {
        var element = Handle(node).Element;
        var outcome = await RunAsync(ApartmentState.MTA, "Uix.ActionMta", gate =>
        {
            if (!element.Patterns.ScrollItem.TryGetPattern(out var scroll))
            {
                return Verification.Unsupported;
            }

            gate.Dispatch(scroll.ScrollIntoView);
            return Verification.None;
        }, cancellationToken).ConfigureAwait(false);
        return outcome.Completed && outcome.Result != Verification.Unsupported;
    }

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        var element = Handle(node).Element;
        var outcome = await RunAsync(ApartmentState.MTA, "Uix.ActionMta", gate =>
        {
            gate.Dispatch(element.Focus);
            return HasFocus(element) ? Verification.Passed : Verification.Failed;
        }, cancellationToken).ConfigureAwait(false);
        return outcome is { Completed: true, Result: Verification.Passed };
    }

    public async ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken) =>
        await _driver.ReadValueAsync(Handle(node), _readTimeout, cancellationToken).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken)
    {
        var points = await _driver.DeadCaptionPointsAsync((nint)topLevelWindow, _readTimeout, cancellationToken).ConfigureAwait(false);
        return points.Select(p => new ActionPoint(p.X, p.Y)).ToArray();
    }

    private async Task<ActionWorkerOutcome<Verification>> RunAsync(
        ApartmentState apartment, string name, Func<DispatchGate, Verification> work, CancellationToken cancellationToken)
    {
        try
        {
            return await _workers.RunAsync(apartment, name, gate =>
            {
                try
                {
                    return work(gate);
                }
                catch (Exception ex) when (Translate(ex, gate.HasBegun) is { } translated)
                {
                    throw translated;
                }
            }, _prepareTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ActionWorkersBusyException ex)
        {
            throw new ActionFailedException("driverError", ex.Message, inner: ex);
        }
    }

    private static ActionExecution ToExecution(ActionWorkerOutcome<Verification> outcome)
    {
        if (outcome.Dispatched)
        {
            return new ActionExecution(Dispatched: true, Warnings: [TargetBusy]);
        }

        return outcome.Result switch
        {
            Verification.Passed when outcome.Completed => new ActionExecution(Verified: true),
            Verification.Failed when outcome.Completed => new ActionExecution(Verified: false, Warnings: [VerifyMismatch]),
            _ => new ActionExecution(),
        };
    }

    /// <summary>Runs on the action's MTA thread; <paramref name="gate"/> marks where the target starts to change.</summary>
    private static Verification Execute(AutomationElement element, ActionRequest request, ActionPlan plan, DispatchGate gate)
    {
        switch (request.Kind)
        {
            case ActionKind.Type:
            {
                var value = element.Patterns.Value.Pattern;
                var secret = element.Properties.IsPassword.TryGetValue(out var password) && password;
                if (secret && !request.Sensitive)
                {
                    // The guard saw a normal field (invariants 16/19, as for CDP/MSAA/Java): never type into a field that turned secret since.
                    throw new ElementStaleException("The field turned into a password field after the checks; nothing was typed.");
                }

                if (secret && !request.Replace)
                {
                    // The planner never chooses this (appending needs the value); a password is never read (invariant 19).
                    throw new ActionNotActionableException("unsupported", "Appending to a password field needs hardware input.", TimeSpan.Zero, 1);
                }

                var text = request.Replace ? request.Text! : (value.Value.ValueOrDefault ?? "") + request.Text;
                gate.Dispatch(() => value.SetValue(text));
                return secret ? Verification.None : Recheck(() => Equals(value.Value.ValueOrDefault, text));
            }

            case ActionKind.Focus:
                gate.Dispatch(element.Focus);
                return Recheck(() => HasFocus(element) ? Verification.Passed : Verification.Failed);

            case ActionKind.Select:
                return request.SelectsItemOfContainer ? SelectInContainer(element, request, gate) : SelectItem(element, request.Additive, gate);

            default:
                // click and invoke: the method the driver planned (SPEC-PHASE4 §5.2: Invoke → Toggle → SelectionItem → ExpandCollapse → default action).
                TryScrollIntoView(element);
                switch (plan.Method)
                {
                    case "uia.invoke":
                        var invoke = element.Patterns.Invoke.Pattern;
                        gate.Dispatch(invoke.Invoke);
                        return Verification.None;
                    case "uia.toggle":
                        var toggle = element.Patterns.Toggle.Pattern;
                        gate.Dispatch(toggle.Toggle);
                        return Verification.None;
                    case "uia.selectionItem":
                        return SelectItem(element, additive: false, gate);
                    case "uia.expandCollapse":
                        var expand = element.Patterns.ExpandCollapse.Pattern;
                        var collapsed = expand.ExpandCollapseState.ValueOrDefault is ExpandCollapseState.Collapsed or ExpandCollapseState.PartiallyExpanded;
                        gate.Dispatch(collapsed ? expand.Expand : expand.Collapse);
                        return Verification.None;
                    case "uia.legacyDefaultAction":
                        var legacy = element.Patterns.LegacyIAccessible.Pattern;
                        gate.Dispatch(legacy.DoDefaultAction);
                        return Verification.None;
                    default:
                        throw new ActionNotActionableException("unsupported", $"'{plan.Method}' is not a UIA method.", TimeSpan.Zero, 1);
                }
        }
    }

    private static Verification SelectItem(AutomationElement item, bool additive, DispatchGate gate)
    {
        var selection = item.Patterns.SelectionItem.Pattern;
        gate.Begin();
        try
        {
            Realize(item);
            TryScrollIntoView(item);
            if (additive)
            {
                selection.AddToSelection();
            }
            else
            {
                selection.Select();
            }
        }
        finally
        {
            gate.End();
        }

        return Recheck(() => item.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault ? Verification.Passed : Verification.Failed);
    }

    /// <summary>
    /// <c>select</c> on a list or combo box (SPEC-PHASE4 §5.6): expand if it has <c>ExpandCollapse</c>, find the item by exact name
    /// or position among the selectable items (<c>ItemContainer</c>, so virtualized items count), realize and scroll it, select it,
    /// and collapse again if the container was collapsed before.
    /// </summary>
    private static Verification SelectInContainer(AutomationElement container, ActionRequest request, DispatchGate gate)
    {
        TryScrollIntoView(container);
        var expand = container.Patterns.ExpandCollapse.TryGetPattern(out var pattern) ? pattern : null;
        var wasCollapsed = expand?.ExpandCollapseState.ValueOrDefault is ExpandCollapseState.Collapsed;

        // Items of a collapsed WPF combo box exist only after the first expansion: try first, expand only if needed.
        var item = FindItem(container, request);
        gate.Begin();
        try
        {
            if (item is null && wasCollapsed)
            {
                expand!.Expand();
                item = FindItem(container, request);
            }

            if (item is null)
            {
                throw new ActionNotActionableException(
                    "notFound",
                    request.ItemText is not null
                        ? "The container has no selectable item with exactly this name (case-sensitive)."
                        : $"The container has fewer than {request.ItemNth} selectable items.",
                    TimeSpan.Zero, 0);
            }

            Realize(item);
            TryScrollIntoView(item);
            if (!item.Patterns.SelectionItem.TryGetPattern(out var selection))
            {
                throw new ActionNotActionableException("unsupported", "The item cannot be selected (no SelectionItem pattern).", TimeSpan.Zero, 1);
            }

            if (request.Additive)
            {
                selection.AddToSelection();
            }
            else
            {
                selection.Select();
            }
        }
        finally
        {
            if (wasCollapsed && expand is not null)
            {
                try
                {
                    if (expand.ExpandCollapseState.ValueOrDefault is not ExpandCollapseState.Collapsed)
                    {
                        expand.Collapse();
                    }
                }
                catch (COMException)
                {
                    // best effort: the selection itself counts
                }
            }

            gate.End();
        }

        return Recheck(() => item.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault ? Verification.Passed : Verification.Failed);
    }

    private static AutomationElement? FindItem(AutomationElement container, ActionRequest request)
    {
        var name = container.Automation.PropertyLibrary.Element.Name;
        if (container.Patterns.ItemContainer.TryGetPattern(out var items))
        {
            if (request.ItemText is { } text)
            {
                // ItemContainer compares like UIA conditions (possibly ignoring case): keep looking for the exact name.
                for (var candidate = items.FindItemByProperty(null, name, text); candidate is not null; candidate = items.FindItemByProperty(candidate, name, text))
                {
                    if (string.Equals(candidate.Properties.Name.ValueOrDefault, text, StringComparison.Ordinal))
                    {
                        return candidate;
                    }
                }

                return null;
            }

            var position = 0;
            for (var candidate = items.FindItemByProperty(null, null, null); candidate is not null; candidate = items.FindItemByProperty(candidate, null, null))
            {
                if (IsSelectable(candidate) && ++position == request.ItemNth)
                {
                    return candidate;
                }
            }

            return null;
        }

        // Without ItemContainer: selectable descendants in document order (e.g. WinForms list and combo boxes via the MSAA proxy).
        var selectable = container.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem).Or(cf.ByControlType(ControlType.TreeItem)).Or(cf.ByControlType(ControlType.DataItem)))
            .Where(IsSelectable)
            .ToArray();
        return request.ItemText is { } exact
            ? selectable.FirstOrDefault(i => string.Equals(i.Properties.Name.ValueOrDefault, exact, StringComparison.Ordinal))
            : request.ItemNth is { } nth && nth <= selectable.Length ? selectable[nth - 1] : null;
    }

    private static bool IsSelectable(AutomationElement element) => element.Patterns.SelectionItem.IsSupported;

    private static void Realize(AutomationElement item)
    {
        if (item.Patterns.VirtualizedItem.TryGetPattern(out var virtualized))
        {
            try
            {
                virtualized.Realize();
            }
            catch (COMException)
            {
                // already realized
            }
        }
    }

    private static void TryScrollIntoView(AutomationElement element)
    {
        try
        {
            if (element.Patterns.ScrollItem.TryGetPattern(out var scroll))
            {
                scroll.ScrollIntoView();
            }
        }
        catch (COMException)
        {
            // not scrollable right now; the action itself decides
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// The re-read after a dispatch that returned: it only verifies. If it fails (the item disappeared, the app is busy), the action
    /// still ran exactly once – the result is "not verified", never an error.
    /// </summary>
    private static Verification Recheck(Func<Verification> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException or FlaUI.Core.Exceptions.PropertyNotSupportedException
                                      or FlaUI.Core.Exceptions.PatternNotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            return Verification.None;
        }
    }

    private static bool HasFocus(AutomationElement element) =>
        element.Properties.HasKeyboardFocus.TryGetValue(out var focus) && focus;

    private static Verification Equals(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.Ordinal) ? Verification.Passed : Verification.Failed;

    private static Exception? Translate(Exception ex, bool dispatched)
    {
        if (ex is ActionNotActionableException or ActionFailedException or OperationCanceledException or ElementStaleException or ElementAccessDeniedException)
        {
            return null;
        }

        if (ex is NotSupportedException && !dispatched)
        {
            return new ActionNotActionableException("unsupported", ex.Message, TimeSpan.Zero, 1);
        }

        for (var inner = ex; inner is not null; inner = inner.InnerException)
        {
            if (inner is COMException com)
            {
                switch (com.HResult)
                {
                    case UiaElementNotEnabled:
                        return new ActionNotActionableException("notEnabled", "The element is disabled.", TimeSpan.Zero, 1);
                    case UiaInvalidOperation or UiaNoClickablePoint:
                        return new ActionFailedException("driverError", $"UI Automation refused the action (0x{com.HResult:X8}).", dispatched, ex);
                }
            }

            if (inner is FlaUI.Core.Exceptions.PatternNotSupportedException)
            {
                return new ActionNotActionableException("unsupported", "The element no longer supports the planned pattern.", TimeSpan.Zero, 1);
            }
        }

        if (UiaErrors.Translate(ex) is { } known)
        {
            return known;
        }

        return new ActionFailedException("driverError", $"The UIA action failed: {ex.GetType().Name}.", dispatched, ex);
    }

    private static UiaElementHandle Handle(INode node) => node is UiaNode uia && uia.Element.NativeElement is UiaElementHandle handle
        ? handle
        : throw new ArgumentException($"Not a UIA element: {node?.Tech ?? "null"}.", nameof(node));

    private enum Verification
    {
        None,
        Passed,
        Failed,
        Unsupported,
    }
}

public sealed partial class UiaDriver
{
    /// <summary>Current text value (<c>Value</c> pattern, else <c>null</c>); never used for password fields.</summary>
    internal Task<string?> ReadValueAsync(UiaElementHandle handle, TimeSpan? timeout, CancellationToken cancellationToken) =>
        RunAsync(handle.Lane, _ =>
        {
            using var live = FlaUI.Core.CacheRequest.ForceNoCache();
            var element = handle.Element;
            if (element.Properties.IsPassword.TryGetValue(out var secret) && secret)
            {
                return null;
            }

            return element.Patterns.Value.TryGetPattern(out var value) ? value.Value.ValueOrDefault : null;
        }, timeout, cancellationToken);

    /// <summary>
    /// D1 step 4 (SPEC-PHASE4 §5.9): points on the UIA <c>TitleBar</c> of a top-level window that are verifiably dead caption area –
    /// <c>WM_NCHITTEST</c> gives <c>HTCAPTION</c>, the window under the point is this window, and the UIA hit test returns the title
    /// bar itself (no button, tab or search box). Tries the middle, then points to the left and right.
    /// </summary>
    internal async Task<IReadOnlyList<ScreenPoint>> DeadCaptionPointsAsync(nint topLevelWindow, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var pid = WindowProbe.ProcessIdOf(topLevelWindow);
        if (topLevelWindow == 0 || pid == 0)
        {
            return [];
        }

        return await RunAsync<IReadOnlyList<ScreenPoint>>(WorkerLane.ForProcess(pid), ctx =>
        {
            var window = ctx.Automation.FromHandle(topLevelWindow);
            var titleBar = window?.FindFirstChild(cf => cf.ByControlType(ControlType.TitleBar));
            if (titleBar is null || titleBar.Properties.IsOffscreen.ValueOrDefault)
            {
                return [];
            }

            var bounds = titleBar.BoundingRectangle;
            var id = titleBar.Properties.RuntimeId.ValueOrDefault;
            if (bounds.IsEmpty || id is not { Length: > 0 })
            {
                return [];
            }

            var points = new List<ScreenPoint>();
            var y = bounds.Y + (bounds.Height / 2);
            foreach (var fraction in new[] { 0.5, 0.35, 0.65, 0.2, 0.8 })
            {
                var x = bounds.X + (int)(bounds.Width * fraction);
                if (WindowProbe.RootOf(WindowProbe.WindowAt(x, y)) != topLevelWindow || !ForegroundControl.IsCaptionAt(topLevelWindow, x, y))
                {
                    continue;
                }

                var hit = ctx.Automation.FromPoint(new Point(x, y));
                if (hit?.Properties.RuntimeId.ValueOrDefault is { } hitId && hitId.AsSpan().SequenceEqual(id))
                {
                    points.Add(new ScreenPoint(x, y));
                }
            }

            return points;
        }, timeout, cancellationToken).ConfigureAwait(false);
    }
}
