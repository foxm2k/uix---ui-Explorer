using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>
/// The UIA side of the action pipeline in S19: reads the target state for the waiter and for <c>dryRun</c> and chooses the
/// semantic method per SPEC-PHASE4 §5.8 (including the blocking risk of WinForms, probe P2). Executing arrives with S20.
/// </summary>
public sealed class UiaActionableDriver(UiaDriver driver, TimeSpan? callTimeout = null) : IActionableDriver
{
    public const string WinFormsFramework = "WinForm";

    public string Tech => UiaDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var facts = await driver.ReadActionFactsAsync(Native(node), callTimeout, cancellationToken).ConfigureAwait(false);
        return StateFor(facts, request);
    }

    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);

        // The window under the point must belong to the target's top-level window (child windows of other processes inside it,
        // e.g. a hosted browser, are part of the target window, as for screenshots in S10).
        var (_, root) = WindowProbe.ProcessIdsAt(point.X, point.Y);
        var expected = state.TopLevelWindow != 0 ? WindowProbe.ProcessIdOf((nint)state.TopLevelWindow) : state.ProcessId;
        if (root == 0 || root != expected)
        {
            return false;
        }

        return await driver.HitTestContainsAsync(Native(node), point.X, point.Y, callTimeout, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken) =>
        await driver.ReadFieldValueAsync(Native(node), callTimeout, cancellationToken).ConfigureAwait(false);

    /// <summary>Maps the facts to the driver-neutral state and the semantic method (pure, unit-tested).</summary>
    public static ActionTargetState StateFor(UiaActionFacts facts, ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(request);
        var patterns = facts.Patterns;
        var editable = patterns.Contains(UiaPatternNames.Value) ? facts.ValueIsReadOnly is false : facts.Role is "edit" or "document";
        var (method, mayBlock, unsupported) = SemanticFor(facts, request, editable);
        return new ActionTargetState
        {
            IsEnabled = facts.IsEnabled,
            IsOffscreen = facts.IsOffscreen,
            Bounds = facts.Bounds is { } b ? new NodeBounds(b.X, b.Y, b.Width, b.Height) : null,
            IsEditable = editable,
            IsSensitive = facts.IsPassword,
            IsFocusable = facts.IsKeyboardFocusable,
            HasFocus = facts.HasKeyboardFocus,
            ProcessId = facts.ProcessId,
            TopLevelWindow = facts.TopLevelWindow,
            SemanticMethod = method,
            SemanticMayBlock = mayBlock,
            HardwarePossible = HardwarePossible(facts, request),
            CanScrollIntoView = patterns.Contains(UiaPatternNames.ScrollItem),
            UnsupportedDetail = unsupported,
        };
    }

    private static (string? Method, bool MayBlock, string? Unsupported) SemanticFor(UiaActionFacts facts, ActionRequest request, bool editable)
    {
        var patterns = facts.Patterns;
        var winForms = string.Equals(facts.FrameworkId, WinFormsFramework, StringComparison.Ordinal);

        // Probe P2: UIA calls into WinForms can block the whole process behind a modal dialog. With an own HWND and a default action,
        // MSAA accDoDefaultAction on that window returns; otherwise the UIA path stays available but auto prefers hardware.
        // D2: an explicit mode "semantic" keeps UIA Invoke (dispatched + TargetBusy if it does not return in 1 s).
        var msaaDefault = winForms && facts.WindowHandle != 0 && facts.LegacyDefaultAction is not null && request.Mode != ActionMode.Semantic;
        switch (request.Kind)
        {
            case ActionKind.Click:
                if (!request.IsPlainClick)
                {
                    return (null, false, "(right, middle and double clicks, modifiers and offsets need hardware input)");
                }

                if (msaaDefault)
                {
                    return ("uia.msaaDefaultAction", false, null);
                }

                var click = patterns.Contains(UiaPatternNames.Invoke) ? "uia.invoke"
                    : patterns.Contains(UiaPatternNames.Toggle) ? "uia.toggle"
                    : patterns.Contains(UiaPatternNames.SelectionItem) ? "uia.selectionItem"
                    : patterns.Contains(UiaPatternNames.ExpandCollapse) ? "uia.expandCollapse"
                    : facts.LegacyDefaultAction is not null ? "uia.legacyDefaultAction"
                    : null;
                return (click, click is not null && winForms, click is null ? "(no Invoke, Toggle, SelectionItem, ExpandCollapse or default action)" : null);

            case ActionKind.Invoke:
                if (!patterns.Contains(UiaPatternNames.Invoke))
                {
                    return (null, false, "(the element has no Invoke pattern; try action.click)");
                }

                return msaaDefault ? ("uia.msaaDefaultAction", false, null) : ("uia.invoke", winForms, null);

            case ActionKind.Type:
                if (!patterns.Contains(UiaPatternNames.Value) || !editable)
                {
                    return (null, false, editable ? "(the field has no Value pattern)" : "(the element is read-only or not a text field)");
                }

                // Appending needs the current value; never read for a secret field.
                return !request.Replace && facts.IsPassword ? (null, false, "(appending to a password field needs hardware input)") : ("uia.setValue", false, null);

            case ActionKind.Select:
                if (request.SelectsItemOfContainer)
                {
                    var container = patterns.Contains(UiaPatternNames.Selection) || patterns.Contains(UiaPatternNames.ExpandCollapse) ||
                                    patterns.Contains(UiaPatternNames.ItemContainer);
                    return container ? ("uia.selectionItem", winForms, null) : (null, false, "(the element is not a list or combo box)");
                }

                return patterns.Contains(UiaPatternNames.SelectionItem)
                    ? ("uia.selectionItem", winForms, null)
                    : (null, false, "(the element is not a selectable item; name an item with itemText/itemNth on its container)");

            case ActionKind.Focus:
                return facts.IsKeyboardFocusable ? ("uia.setFocus", false, null) : (null, false, "(the element is not keyboard-focusable)");

            default:
                return (null, false, null); // sendKeys: hardware only in UIA
        }
    }

    // Typing by keyboard is always possible in principle; whether the target takes text is the "editable" check (notEditable).
    private static bool HardwarePossible(UiaActionFacts facts, ActionRequest request) => request.Kind switch
    {
        ActionKind.Click or ActionKind.SendKeys or ActionKind.Type => true,
        ActionKind.Select => !request.SelectsItemOfContainer && facts.Patterns.Contains(UiaPatternNames.SelectionItem),
        _ => false,
    };

    private static object Native(INode node) => node is UiaNode uia
        ? uia.Element.NativeElement
        : throw new ArgumentException($"Not a UIA element: {node?.Tech ?? "null"}.", nameof(node));
}
