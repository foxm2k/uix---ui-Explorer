using Uix.Core.Actions;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia.Tests;

/// <summary>Semantic method and blocking risk per SPEC-PHASE4 §5.8 (probe P2), from the facts the UIA reader collects.</summary>
public sealed class UiaActionableDriverTests
{
    private static readonly ActionRequest Click = new() { Kind = ActionKind.Click };

    [Fact]
    public void Click_follows_the_pattern_chain()
    {
        Assert.Equal("uia.invoke", Method(Facts("Invoke", "Toggle"), Click));
        Assert.Equal("uia.toggle", Method(Facts("Toggle", "SelectionItem"), Click));
        Assert.Equal("uia.selectionItem", Method(Facts("SelectionItem", "ExpandCollapse"), Click));
        Assert.Equal("uia.expandCollapse", Method(Facts("ExpandCollapse"), Click));
        Assert.Equal("uia.legacyDefaultAction", Method(Facts("LegacyIAccessible") with { LegacyDefaultAction = "Press" }, Click));

        var none = UiaActionableDriver.StateFor(Facts("LegacyIAccessible"), Click);
        Assert.Null(none.SemanticMethod);
        Assert.True(none.HardwarePossible);
        Assert.Null(Method(Facts("Invoke"), Click with { Button = ClickButton.Right }));
    }

    [Fact]
    public void WinForms_prefers_msaa_with_an_own_window_and_marks_the_uia_path_as_blocking_otherwise()
    {
        var withWindow = Facts("Invoke", "LegacyIAccessible") with { FrameworkId = "WinForm", WindowHandle = 0x1234, LegacyDefaultAction = "Press" };
        var state = UiaActionableDriver.StateFor(withWindow, Click);
        Assert.Equal("uia.msaaDefaultAction", state.SemanticMethod);
        Assert.False(state.SemanticMayBlock);
        Assert.Equal("uia.msaaDefaultAction", UiaActionableDriver.StateFor(withWindow, new ActionRequest { Kind = ActionKind.Invoke }).SemanticMethod);

        // D2: an explicit "semantic" keeps UIA Invoke, marked as blocking (dispatched + TargetBusy possible).
        var explicitSemantic = UiaActionableDriver.StateFor(withWindow, new ActionRequest { Kind = ActionKind.Invoke, Mode = ActionMode.Semantic });
        Assert.Equal("uia.invoke", explicitSemantic.SemanticMethod);
        Assert.True(explicitSemantic.SemanticMayBlock);
        Assert.Equal("uia.invoke", UiaActionableDriver.StateFor(withWindow, Click with { Mode = ActionMode.Semantic }).SemanticMethod);

        var noWindow = withWindow with { WindowHandle = 0 };
        var blocking = UiaActionableDriver.StateFor(noWindow, Click);
        Assert.Equal("uia.invoke", blocking.SemanticMethod);
        Assert.True(blocking.SemanticMayBlock);

        // auto therefore plans hardware; with semantic only it keeps the blocking path (TargetBusy is possible).
        Assert.Equal(ActionMode.Hardware, ActionPlanner.Plan(Click, blocking, true, true).Plan!.Mode);
        var semantic = ActionPlanner.Plan(Click, blocking, true, false).Plan!;
        Assert.Equal("uia.invoke", semantic.Method);
        Assert.True(semantic.MayBlock);

        var noDefault = withWindow with { LegacyDefaultAction = null };
        Assert.True(UiaActionableDriver.StateFor(noDefault, Click).SemanticMayBlock);
        Assert.False(UiaActionableDriver.StateFor(Facts("Invoke") with { FrameworkId = "WPF" }, Click).SemanticMayBlock);
    }

    [Fact]
    public void Type_needs_a_writable_value_and_never_appends_to_a_password()
    {
        var type = new ActionRequest { Kind = ActionKind.Type, Text = "x" };
        var edit = Facts("Value") with { Role = "edit", ValueIsReadOnly = false };
        var state = UiaActionableDriver.StateFor(edit, type);
        Assert.Equal("uia.setValue", state.SemanticMethod);
        Assert.True(state.IsEditable);
        Assert.True(state.HardwarePossible);

        var readOnly = UiaActionableDriver.StateFor(edit with { ValueIsReadOnly = true }, type);
        Assert.False(readOnly.IsEditable);
        Assert.Null(readOnly.SemanticMethod);

        // An edit without Value pattern is still editable by keyboard.
        var plain = UiaActionableDriver.StateFor(Facts() with { Role = "edit" }, type);
        Assert.True(plain.IsEditable);
        Assert.Null(plain.SemanticMethod);

        var password = edit with { IsPassword = true };
        Assert.True(UiaActionableDriver.StateFor(password, type).IsSensitive);
        Assert.Equal("uia.setValue", Method(password, type));
        Assert.Null(Method(password, type with { Replace = false }));
    }

    [Fact]
    public void Invoke_select_focus_and_send_keys()
    {
        var invoke = new ActionRequest { Kind = ActionKind.Invoke };
        Assert.Equal("uia.invoke", Method(Facts("Invoke"), invoke));
        var noInvoke = UiaActionableDriver.StateFor(Facts("Toggle"), invoke);
        Assert.Null(noInvoke.SemanticMethod);
        Assert.False(noInvoke.HardwarePossible);
        Assert.Contains("action.click", noInvoke.UnsupportedDetail);

        var item = new ActionRequest { Kind = ActionKind.Select };
        Assert.Equal("uia.selectionItem", Method(Facts("SelectionItem"), item));
        Assert.True(UiaActionableDriver.StateFor(Facts("SelectionItem"), item).HardwarePossible);
        var ofContainer = item with { ItemText = "B" };
        Assert.Equal("uia.selectionItem", Method(Facts("ExpandCollapse", "Selection"), ofContainer));
        Assert.False(UiaActionableDriver.StateFor(Facts("Selection"), ofContainer).HardwarePossible);
        Assert.Null(Method(Facts("Invoke"), ofContainer));

        var focus = new ActionRequest { Kind = ActionKind.Focus };
        Assert.Equal("uia.setFocus", Method(Facts() with { IsKeyboardFocusable = true }, focus));
        Assert.Null(Method(Facts(), focus));

        var keys = UiaActionableDriver.StateFor(Facts("Invoke"), new ActionRequest { Kind = ActionKind.SendKeys });
        Assert.Null(keys.SemanticMethod);
        Assert.True(keys.HardwarePossible);
    }

    [Fact]
    public void State_carries_bounds_process_window_and_scrolling()
    {
        var state = UiaActionableDriver.StateFor(
            Facts("ScrollItem") with { Bounds = new ScreenRect(10, 20, 30, 40), ProcessId = 42, TopLevelWindow = 0x99, IsOffscreen = true, IsEnabled = false },
            Click);
        Assert.Equal(new Core.Drivers.NodeBounds(10, 20, 30, 40), state.Bounds);
        Assert.Equal((42, 0x99L), (state.ProcessId, state.TopLevelWindow));
        Assert.True(state.IsOffscreen);
        Assert.False(state.IsEnabled);
        Assert.True(state.CanScrollIntoView);
    }

    private static string? Method(UiaActionFacts facts, ActionRequest request) => UiaActionableDriver.StateFor(facts, request).SemanticMethod;

    private static UiaActionFacts Facts(params string[] patterns) => new(
        IsEnabled: true, IsOffscreen: false, Bounds: new ScreenRect(0, 0, 50, 20), IsKeyboardFocusable: false, HasKeyboardFocus: false,
        IsPassword: false, FrameworkId: "WPF", WindowHandle: 0, ProcessId: 1, Role: "button", Patterns: patterns.ToHashSet(), ValueIsReadOnly: null,
        LegacyDefaultAction: null, TopLevelWindow: 0);
}
