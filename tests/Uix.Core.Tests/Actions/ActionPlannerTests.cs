using Uix.Core.Actions;
using Uix.Core.Drivers;

namespace Uix.Core.Tests.Actions;

/// <summary>Mode selection (SPEC-PHASE4 §5.8, probes P2 → D2) and actionability rules (§4.2).</summary>
public class ActionPlannerTests
{
    private static readonly ActionRequest Click = new() { Kind = ActionKind.Click };

    private static ActionTargetState State(string? semantic = "x.invoke", bool mayBlock = false, bool hardware = true) => new()
    {
        IsEnabled = true,
        Bounds = new NodeBounds(10, 10, 100, 20),
        SemanticMethod = semantic,
        SemanticMayBlock = mayBlock,
        HardwarePossible = hardware,
    };

    private static ActionPlan Planned(ActionRequest request, ActionTargetState state, bool semantic = true, bool hardware = true)
    {
        var outcome = ActionPlanner.Plan(request, state, semantic, hardware);
        Assert.True(outcome.Plan is not null, outcome.Message);
        return outcome.Plan;
    }

    private static PlanFailureReason Failed(ActionRequest request, ActionTargetState state, bool semantic = true, bool hardware = true)
    {
        var outcome = ActionPlanner.Plan(request, state, semantic, hardware);
        Assert.Null(outcome.Plan);
        Assert.False(string.IsNullOrEmpty(outcome.Message));
        return outcome.Failure!.Value;
    }

    [Fact]
    public void Auto_prefers_a_non_blocking_semantic_method() =>
        Assert.Equal(new ActionPlan(ActionMode.Semantic, "x.invoke"), Planned(Click, State()));

    [Fact]
    public void Auto_avoids_a_blocking_semantic_method_when_hardware_is_possible()
    {
        // WinForms without own HWND, Java clicks (probe P2): hardware instead of UIA Invoke / doAccessibleActions.
        Assert.Equal(new ActionPlan(ActionMode.Hardware, "sendInput.click"), Planned(Click, State(mayBlock: true)));
    }

    [Fact]
    public void Auto_falls_back_to_the_blocking_method_only_when_hardware_is_impossible_or_not_allowed()
    {
        var plan = Planned(Click, State(mayBlock: true, hardware: false));
        Assert.Equal((ActionMode.Semantic, true), (plan.Mode, plan.MayBlock));
        Assert.Equal(ActionMode.Semantic, Planned(Click, State(mayBlock: true), hardware: false).Mode);
    }

    [Fact]
    public void Auto_uses_hardware_without_a_semantic_method()
    {
        var rightClick = Click with { Button = ClickButton.Right };
        Assert.Equal(ActionMode.Hardware, Planned(rightClick, State(semantic: null)).Mode);
        Assert.Equal(PlanFailureReason.ModeNotAllowed, Failed(rightClick, State(semantic: null), hardware: false));
        Assert.Equal(PlanFailureReason.Unsupported, Failed(rightClick, State(semantic: null, hardware: false)));
    }

    [Fact]
    public void Explicit_semantic_is_strict()
    {
        var semantic = Click with { Mode = ActionMode.Semantic };
        Assert.Equal((ActionMode.Semantic, true), (Planned(semantic, State(mayBlock: true)).Mode, Planned(semantic, State(mayBlock: true)).MayBlock));
        Assert.Equal(PlanFailureReason.NoSemanticEquivalent, Failed(semantic, State(semantic: null)));
        Assert.Equal(PlanFailureReason.ModeNotAllowed, Failed(semantic, State(), semantic: false));
    }

    [Fact]
    public void Explicit_hardware_is_strict()
    {
        var hardware = Click with { Mode = ActionMode.Hardware };
        Assert.Equal(new ActionPlan(ActionMode.Hardware, "sendInput.click"), Planned(hardware, State()));
        Assert.Equal(PlanFailureReason.Unsupported, Failed(hardware, State(hardware: false)));
        Assert.Equal(PlanFailureReason.ModeNotAllowed, Failed(hardware, State(), hardware: false));
        Assert.Equal(PlanFailureReason.Unsupported, Failed(new ActionRequest { Kind = ActionKind.Invoke, Mode = ActionMode.Hardware }, State()));
    }

    [Theory]
    [InlineData(ActionKind.Click, "sendInput.click")]
    [InlineData(ActionKind.Select, "sendInput.click")]
    [InlineData(ActionKind.Type, "sendInput.unicode")]
    [InlineData(ActionKind.SendKeys, "sendInput.keys")]
    [InlineData(ActionKind.Invoke, null)]
    [InlineData(ActionKind.Focus, null)]
    public void Hardware_methods(ActionKind kind, string? method) => Assert.Equal(method, ActionPlanner.HardwareMethod(kind));

    [Fact]
    public void Checks_follow_the_matrix()
    {
        var screen = new NodeBounds(0, 0, 1920, 1080);
        var state = State();
        string[] Names(ActionRequest request, ActionPlan plan, bool targetsPoint = false) =>
            ActionabilityRules.Evaluate(request, plan, state, screen, targetsPoint, receivesEvents: true).Select(c => c.Name).ToArray();

        var semantic = new ActionPlan(ActionMode.Semantic, "x");
        var hardware = new ActionPlan(ActionMode.Hardware, "sendInput.click");
        Assert.Equal(["supported", "visible", "enabled"], Names(Click, semantic));
        Assert.Equal(["supported", "visible", "enabled", "receivesEvents"], Names(Click, semantic, targetsPoint: true));
        Assert.Equal(["supported", "visible", "enabled", "receivesEvents"], Names(Click, hardware));
        Assert.Equal(["supported", "visible", "enabled", "editable"], Names(new ActionRequest { Kind = ActionKind.Type, Text = "x" }, semantic));
        Assert.Equal(["supported", "enabled"], Names(new ActionRequest { Kind = ActionKind.Invoke }, semantic));
        Assert.Equal(["supported", "enabled"], Names(new ActionRequest { Kind = ActionKind.Focus }, semantic));
        Assert.Equal(["supported", "enabled"], Names(new ActionRequest { Kind = ActionKind.Select }, semantic));
        Assert.Equal(["supported", "visible", "enabled", "receivesEvents"], Names(new ActionRequest { Kind = ActionKind.Select }, hardware));
        Assert.True(ActionabilityRules.RequiresStable(ActionKind.Click, hardware));
        Assert.False(ActionabilityRules.RequiresStable(ActionKind.Click, semantic));
    }

    [Fact]
    public void Visibility_and_scrolling()
    {
        var screen = new NodeBounds(0, 0, 1920, 1080);
        var plan = new ActionPlan(ActionMode.Semantic, "x");
        ActionCheck[] Checks(ActionTargetState state) => ActionabilityRules.Evaluate(Click, plan, state, screen, false, null).ToArray();

        Assert.Equal("the element is offscreen", Checks(State() with { IsOffscreen = true }).Single(c => c.Name == "visible") is { Passed: false } c1 ? c1.Detail : null);
        Assert.Equal("the element lies outside the screens", Checks(State() with { Bounds = new NodeBounds(3000, 0, 10, 10) }).Single(c => c.Name == "visible").Detail);
        Assert.Equal("the element has no rectangle", Checks(State() with { Bounds = null }).Single(c => c.Name == "visible").Detail);
        var scrolled = Checks(State() with { IsOffscreen = true, CanScrollIntoView = true });
        Assert.True(scrolled.Single(c => c.Name == "visible").Passed);
        Assert.Contains(scrolled, c => c.Name == "needsScroll");
    }

    [Fact]
    public void Click_points_and_offsets()
    {
        var bounds = new NodeBounds(100, 200, 50, 20);
        Assert.Equal(new ActionPoint(125, 210), ActionabilityRules.ClickPoint(bounds, null));
        Assert.Equal(new ActionPoint(101, 202), ActionabilityRules.ClickPoint(bounds, new ActionPoint(1, 2)));
        Assert.Null(ActionabilityRules.ClickPoint(bounds, new ActionPoint(50, 0)));
        Assert.Null(ActionabilityRules.ClickPoint(bounds, new ActionPoint(-1, 0)));
        var check = ActionabilityRules.Evaluate(Click with { Offset = new ActionPoint(80, 1) }, new ActionPlan(ActionMode.Hardware, "sendInput.click"),
            State() with { Bounds = bounds }, new NodeBounds(0, 0, 1920, 1080), false, true)[0];
        Assert.Equal(("supported", false), (check.Name, check.Passed));
    }

    [Fact]
    public void The_request_never_prints_its_text()
    {
        var request = new ActionRequest { Kind = ActionKind.Type, Text = "hunter2-secret" };
        Assert.DoesNotContain("hunter2", request.ToString());
        Assert.Contains("<redacted 14 chars>", request.ToString());
    }
}
