using Uix.Core.Drivers;

namespace Uix.Core.Actions;

/// <summary>Why no plan exists (maps to <c>NotActionable noSemanticEquivalent|unsupported</c> or <c>ActionDenied modeNotAllowed</c>).</summary>
public enum PlanFailureReason
{
    NoSemanticEquivalent,
    Unsupported,
    ModeNotAllowed,
}

/// <summary>Either <see cref="Plan"/> or <see cref="Failure"/> (with <see cref="Message"/>) is set.</summary>
public sealed record PlanOutcome(ActionPlan? Plan, PlanFailureReason? Failure = null, string? Message = null)
{
    public static PlanOutcome Fail(PlanFailureReason reason, string message) => new(null, reason, message);
}

/// <summary>
/// Mode selection (SPEC-PHASE4 §5.8), driver-neutral: the driver reports its semantic method, whether that method can block on
/// a modal dialog and whether a hardware path exists; the policy says which modes are allowed. <c>auto</c> decides here, before
/// the dispatch, and never changes afterwards (CLAUDE.md invariant 17).
/// </summary>
public static class ActionPlanner
{
    public static PlanOutcome Plan(ActionRequest request, ActionTargetState state, bool semanticAllowed, bool hardwareAllowed)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        var semantic = state.SemanticMethod is { } method ? new ActionPlan(ActionMode.Semantic, method) { MayBlock = state.SemanticMayBlock } : null;
        var hardwareMethod = HardwareMethod(request.Kind, state);
        var hardware = state.HardwarePossible && hardwareMethod is { } hw ? new ActionPlan(ActionMode.Hardware, hw) : null;
        var action = Name(request.Kind);
        switch (request.Mode)
        {
            case ActionMode.Semantic:
                if (!semanticAllowed)
                {
                    return PlanOutcome.Fail(PlanFailureReason.ModeNotAllowed, "The daemon's policy does not allow semantic actions.");
                }

                return semantic is not null
                    ? new PlanOutcome(semantic)
                    : PlanOutcome.Fail(PlanFailureReason.NoSemanticEquivalent, hardware is not null
                        ? $"This {action} has no semantic equivalent on this element; use mode 'auto' or 'hardware'."
                        : $"This {action} has no semantic equivalent on this element.{Detail(state)}");

            case ActionMode.Hardware:
                if (hardwareMethod is null)
                {
                    if (state.NoSemanticActions)
                    {
                        return PlanOutcome.Fail(PlanFailureReason.NoSemanticEquivalent, $"This {action} has neither a semantic nor a hardware path on this element.{Detail(state)}");
                    }

                    return PlanOutcome.Fail(PlanFailureReason.Unsupported, $"{action} has no hardware mode.");
                }

                if (!hardwareAllowed)
                {
                    return PlanOutcome.Fail(PlanFailureReason.ModeNotAllowed, "The daemon's policy does not allow hardware input (--no-hardware).");
                }

                return hardware is not null
                    ? new PlanOutcome(hardware)
                    : PlanOutcome.Fail(
                        state.NoSemanticActions ? PlanFailureReason.NoSemanticEquivalent : PlanFailureReason.Unsupported,
                        $"This {action} cannot be done with hardware input on this element.{Detail(state)}");

            default:
                var semanticOk = semantic is not null && semanticAllowed;
                var hardwareOk = hardware is not null && hardwareAllowed;

                // A semantic path that can block on a modal dialog is used only if hardware is not possible (probe P2, D2).
                if (semanticOk && (!semantic!.MayBlock || !hardwareOk))
                {
                    return new PlanOutcome(semantic);
                }

                if (hardwareOk)
                {
                    return new PlanOutcome(hardware);
                }

                if (semantic is not null || hardware is not null)
                {
                    var possible = semantic is not null ? "semantic" : "hardware";
                    return PlanOutcome.Fail(PlanFailureReason.ModeNotAllowed,
                        $"This {action} needs {possible} mode on this element, which the daemon's policy does not allow.");
                }

                return state.NoSemanticActions
                    ? PlanOutcome.Fail(PlanFailureReason.NoSemanticEquivalent, $"This {action} has no semantic equivalent on this element and no hardware path.{Detail(state)}")
                    : PlanOutcome.Fail(PlanFailureReason.Unsupported, $"This {action} is not supported on this element.{Detail(state)}");
        }
    }

    /// <summary>
    /// The hardware implementation of an action on an element: <see cref="HardwareMethod(ActionKind)"/>, plus <c>focus</c> as a click
    /// where the driver allows it (<see cref="ActionTargetState.FocusByClick"/>).
    /// </summary>
    public static string? HardwareMethod(ActionKind kind, ActionTargetState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return HardwareMethod(kind) ?? (kind == ActionKind.Focus && state.FocusByClick ? "sendInput.click" : null);
    }

    /// <summary>The hardware implementation of an action, or <c>null</c> if it has none (<c>invoke</c>, <c>focus</c>).</summary>
    public static string? HardwareMethod(ActionKind kind) => kind switch
    {
        ActionKind.Click or ActionKind.Select => "sendInput.click",
        ActionKind.Type => "sendInput.unicode",
        ActionKind.SendKeys => "sendInput.keys",
        _ => null,
    };

    /// <summary>Wire name of an action (<c>sendKeys</c>, …).</summary>
    public static string Name(ActionKind kind) => kind switch
    {
        ActionKind.SendKeys => "sendKeys",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static string Detail(ActionTargetState state) => state.UnsupportedDetail is { Length: > 0 } detail ? " " + detail : "";
}

/// <summary>Names of the actionability checks (SPEC-PHASE4 §4.2) as they appear in <c>ActionResult.checks</c>.</summary>
public static class ActionCheckNames
{
    public const string Unique = "unique";
    public const string Supported = "supported";
    public const string Visible = "visible";
    public const string Enabled = "enabled";
    public const string Editable = "editable";
    public const string Stable = "stable";
    public const string ReceivesEvents = "receivesEvents";

    /// <summary>Informational: the element is offscreen and is scrolled into view before the dispatch (not in <c>dryRun</c>).</summary>
    public const string NeedsScroll = "needsScroll";
}

/// <summary>Which checks an action needs (SPEC-PHASE4 §4.2) and how they are evaluated from a driver's state.</summary>
public static class ActionabilityRules
{
    /// <summary>
    /// Pointer and keyboard actions need a visible element; hardware selection too, and a semantic <c>invoke</c> that targets a point
    /// (CDP: <c>invoke</c> is the semantic click, SPEC-PHASE4 §5.5).
    /// </summary>
    public static bool RequiresVisible(ActionKind kind, ActionPlan plan, bool semanticTargetsPoint = false) =>
        kind is ActionKind.Click or ActionKind.Type or ActionKind.SendKeys ||
        (kind is ActionKind.Select or ActionKind.Focus && plan.Mode == ActionMode.Hardware) ||
        (kind == ActionKind.Invoke && plan.Mode == ActionMode.Semantic && semanticTargetsPoint);

    public static bool RequiresStable(ActionKind kind, ActionPlan plan) =>
        plan.Mode == ActionMode.Hardware && kind is ActionKind.Click or ActionKind.Type or ActionKind.SendKeys or ActionKind.Select or ActionKind.Focus;

    /// <summary>Hardware pointer paths, and semantic clicks/invokes that target a point (CDP <c>Input.*</c>), need a pointer that reaches the element.</summary>
    public static bool RequiresReceivesEvents(ActionKind kind, ActionPlan plan, bool semanticTargetsPoint) =>
        (kind is ActionKind.Click or ActionKind.Select or ActionKind.Focus && plan.Mode == ActionMode.Hardware) ||
        (kind is ActionKind.Click or ActionKind.Invoke && plan.Mode == ActionMode.Semantic && semanticTargetsPoint);

    /// <summary>Where a pointer action lands: the centre, or <paramref name="offset"/> from the top-left; <c>null</c> = offset outside.</summary>
    public static ActionPoint? ClickPoint(NodeBounds bounds, ActionPoint? offset)
    {
        if (offset is { } o)
        {
            return o.X >= 0 && o.Y >= 0 && o.X < bounds.Width && o.Y < bounds.Height ? new ActionPoint(bounds.X + o.X, bounds.Y + o.Y) : null;
        }

        return new ActionPoint(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    /// <summary>
    /// The state checks of one round (without <c>unique</c> and <c>stable</c>, which the waiter adds), in report order:
    /// supported, visible, needsScroll (only if it applies), enabled, editable, receivesEvents. <paramref name="receivesEvents"/>
    /// is the driver's hit test at the click point; <c>null</c> = not needed or not measurable yet.
    /// </summary>
    /// <param name="screen">The virtual screen; an element outside it is not visible.</param>
    public static IReadOnlyList<ActionCheck> Evaluate(
        ActionRequest request, ActionPlan plan, ActionTargetState state, NodeBounds screen, bool semanticTargetsPoint, bool? receivesEvents)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(state);
        var checks = new List<ActionCheck>();
        var offsetInside = request.Offset is null || state.Bounds is not { } b || ClickPoint(b, request.Offset) is not null;
        checks.Add(new ActionCheck(ActionCheckNames.Supported, offsetInside, offsetInside ? plan.Method : "offset lies outside the element"));

        var needsScroll = false;
        if (RequiresVisible(request.Kind, plan, semanticTargetsPoint))
        {
            var visible = IsVisible(state, screen);
            needsScroll = !visible && state.CanScrollIntoView && state.Bounds is { IsEmpty: false };
            checks.Add(new ActionCheck(ActionCheckNames.Visible, visible || needsScroll, visible ? null : needsScroll ? "after scrolling into view" : VisibilityDetail(state, screen)));
            if (needsScroll)
            {
                checks.Add(new ActionCheck(ActionCheckNames.NeedsScroll, true, "the element is scrolled into view before the action"));
            }
        }

        checks.Add(new ActionCheck(ActionCheckNames.Enabled, state.IsEnabled, state.IsEnabled ? null : "the element is disabled"));
        if (request.Kind == ActionKind.Type)
        {
            checks.Add(new ActionCheck(ActionCheckNames.Editable, state.IsEditable, state.IsEditable ? null : "the element is read-only or not a text field"));
        }

        if (RequiresReceivesEvents(request.Kind, plan, semanticTargetsPoint) && !needsScroll && receivesEvents is { } receives)
        {
            checks.Add(new ActionCheck(ActionCheckNames.ReceivesEvents, receives, receives ? null : "another element or window covers the click point"));
        }

        return checks;
    }

    /// <summary>
    /// One round's checks of a planned target, including the driver's hit test where the plan needs it (the click point is the
    /// centre or the offset of the current rectangle).
    /// </summary>
    public static async ValueTask<TargetEvaluation> EvaluateAsync(
        IActionableDriver driver, INode node, ActionRequest request, ActionTargetState state, ActionPlan plan, NodeBounds screen,
        CancellationToken cancellationToken, object? payload = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(plan);
        bool? receives = null;
        if (RequiresReceivesEvents(request.Kind, plan, state.SemanticTargetsPoint) && IsVisible(state, screen) &&
            state.Bounds is { } bounds && ClickPoint(bounds, request.Offset) is { } point)
        {
            receives = await driver.ReceivesEventsAsync(node, state, point, plan.Mode, cancellationToken).ConfigureAwait(false);
        }

        var checks = Evaluate(request, plan, state, screen, state.SemanticTargetsPoint, receives);
        return new TargetEvaluation(checks, RequiresStable(request.Kind, plan), state.Bounds, payload);
    }

    public static bool IsVisible(ActionTargetState state, NodeBounds screen) =>
        state.Bounds is { IsEmpty: false } bounds && !state.IsOffscreen && Intersects(bounds, screen);

    /// <summary>The NotActionable reason of a failed check.</summary>
    public static string ReasonFor(string check) => check switch
    {
        ActionCheckNames.Visible => "notVisible",
        ActionCheckNames.Enabled => "notEnabled",
        ActionCheckNames.Editable => "notEditable",
        ActionCheckNames.Stable => "notStable",
        ActionCheckNames.ReceivesEvents => "occluded",
        ActionCheckNames.Supported => "unsupported",
        _ => "notFound",
    };

    private static string VisibilityDetail(ActionTargetState state, NodeBounds screen) =>
        state.Bounds is not { IsEmpty: false } ? "the element has no rectangle"
        : state.IsOffscreen ? "the element is offscreen"
        : !Intersects(state.Bounds.Value, screen) ? "the element lies outside the screens"
        : "the element is not visible";

    private static bool Intersects(NodeBounds a, NodeBounds b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
}
