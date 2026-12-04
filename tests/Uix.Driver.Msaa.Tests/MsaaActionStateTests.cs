using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Msaa.Actions;

namespace Uix.Driver.Msaa.Tests;

/// <summary>S21b: the MSAA state mapping and the choice of the semantic method (pure, no desktop).</summary>
public sealed class MsaaActionStateTests
{
    private const int Focusable = MsaaActionableDriver.StateFocusable;

    [Fact]
    public void Default_action_decides_click_and_invoke_and_never_blocks()
    {
        var button = Facts(43, Focusable, "Drücken");
        var click = MsaaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Click });
        Assert.Equal((MsaaActionableDriver.DoDefaultAction, false, true), (click.SemanticMethod, click.SemanticMayBlock, click.HardwarePossible));
        Assert.Equal(MsaaActionableDriver.DoDefaultAction, MsaaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Invoke }).SemanticMethod);
        Assert.Null(MsaaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Click, Button = ClickButton.Right }).SemanticMethod);

        // AK-MS2: without a default action there is no semantic way; auto clicks by hardware (the planner decides).
        var none = MsaaActionableDriver.StateFor(Facts(43, Focusable, null), new ActionRequest { Kind = ActionKind.Click });
        Assert.Null(none.SemanticMethod);
        Assert.True(none.HardwarePossible);
        Assert.False(MsaaActionableDriver.StateFor(Facts(43, Focusable, null), new ActionRequest { Kind = ActionKind.Invoke }).HardwarePossible);
    }

    [Fact]
    public void States_map_to_enabled_visible_editable_and_sensitive()
    {
        var disabled = MsaaActionableDriver.StateFor(Facts(43, MsaaActionableDriver.StateUnavailable, "Drücken"), new ActionRequest { Kind = ActionKind.Click });
        Assert.False(disabled.IsEnabled);
        Assert.True(MsaaActionableDriver.StateFor(Facts(43, MsaaVocabulary.StateInvisible, "Drücken"), new ActionRequest { Kind = ActionKind.Click }).IsOffscreen);
        Assert.True(MsaaActionableDriver.StateFor(Facts(43, 0, "Drücken", bounds: new NodeBounds(0, 0, 0, 0)), new ActionRequest { Kind = ActionKind.Click }).IsOffscreen);

        var text = MsaaActionableDriver.StateFor(Facts(42, Focusable), new ActionRequest { Kind = ActionKind.Type, Text = "x" });
        Assert.Equal((true, false, MsaaActionableDriver.PutValue), (text.IsEditable, text.IsSensitive, text.SemanticMethod));
        var readOnly = MsaaActionableDriver.StateFor(Facts(42, MsaaActionableDriver.StateReadOnly), new ActionRequest { Kind = ActionKind.Type, Text = "x" });
        Assert.Equal((false, (string?)null), (readOnly.IsEditable, readOnly.SemanticMethod));
        Assert.False(MsaaActionableDriver.StateFor(Facts(43, 0, "Drücken"), new ActionRequest { Kind = ActionKind.Type, Text = "x" }).IsEditable);

        // AK-G3: STATE_SYSTEM_PROTECTED is sensitive; replacing works, appending would need the secret.
        var secret = Facts(42, MsaaDriver.StateProtected | Focusable, readable: false);
        Assert.True(MsaaActionableDriver.StateFor(secret, new ActionRequest { Kind = ActionKind.Type, Text = "x" }).IsSensitive);
        Assert.Equal(MsaaActionableDriver.PutValue, MsaaActionableDriver.StateFor(secret, new ActionRequest { Kind = ActionKind.Type, Text = "x" }).SemanticMethod);
        Assert.Null(MsaaActionableDriver.StateFor(secret, new ActionRequest { Kind = ActionKind.Type, Text = "x", Replace = false }).SemanticMethod);
        Assert.Null(MsaaActionableDriver.StateFor(Facts(42, Focusable, readable: false), new ActionRequest { Kind = ActionKind.Type, Text = "x", Replace = false }).SemanticMethod);
    }

    [Fact]
    public void Select_and_focus_use_acc_select()
    {
        var item = ActionRequestFor(ActionKind.Select);
        var byName = new ActionRequest { Kind = ActionKind.Select, ItemText = "Grün" };
        Assert.Equal(MsaaActionableDriver.Select, MsaaActionableDriver.StateFor(Facts(33, 0), byName).SemanticMethod);
        Assert.Equal(MsaaActionableDriver.Select, MsaaActionableDriver.StateFor(Facts(46, 0), byName).SemanticMethod);
        Assert.Null(MsaaActionableDriver.StateFor(Facts(43, 0, "Drücken"), byName).SemanticMethod);
        Assert.False(MsaaActionableDriver.StateFor(Facts(33, 0), byName).HardwarePossible);

        var selectable = MsaaActionableDriver.StateFor(Facts(34, MsaaActionableDriver.StateSelectable, simple: true), item);
        Assert.Equal((MsaaActionableDriver.Select, true), (selectable.SemanticMethod, selectable.HardwarePossible));
        Assert.Null(MsaaActionableDriver.StateFor(Facts(34, 0, simple: true), item).SemanticMethod);

        Assert.Equal(MsaaActionableDriver.Select, MsaaActionableDriver.StateFor(Facts(42, Focusable), ActionRequestFor(ActionKind.Focus)).SemanticMethod);
        Assert.Null(MsaaActionableDriver.StateFor(Facts(41, 0), ActionRequestFor(ActionKind.Focus)).SemanticMethod);
        Assert.True(MsaaActionableDriver.StateFor(Facts(42, Focusable | MsaaActionableDriver.StateFocused), ActionRequestFor(ActionKind.Focus)).HasFocus);
    }

    private static ActionRequest ActionRequestFor(ActionKind kind) => new() { Kind = kind };

    private static MsaaActionFacts Facts(int role, int state, string? defaultAction = null, bool readable = true, bool simple = false, NodeBounds? bounds = null) =>
        new(MsaaVocabulary.RoleName(role), role, state, bounds ?? new NodeBounds(10, 10, 50, 20), defaultAction, readable, 1234, 0x10, simple);
}
