using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Sap.Actions;
using Uix.Driver.Sap.Com;
using Uix.Driver.Sap.Tests.Fakes;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests;

/// <summary>
/// SAP actions (S30b, SPEC-PHASE6 §11.8) against <c>FakeSapGuiApi</c>: the method per role, the virtual keys, one mutating call per
/// action from the action catalogue under a grant, verification without reading a password, the 1-s deadline of a server round trip,
/// and reads that never touch an action member.
/// </summary>
public sealed class SapActionTests : IDisposable
{
    private readonly SapHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _h.Dispose();

    private async Task<SapNode> NodeAsync(string inner)
    {
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze("window >> sap::" + inner, _h.Drivers).Ast!, _h.Drivers, MatchOptions.Default, Ct);
        return (SapNode)Assert.Single(result.Matches);
    }

    private static KeySequence Keys(string text) => KeyChordParser.Parse(text).Sequence ?? throw new ArgumentException(text);

    private static ActionRequest Request(ActionKind kind, Func<ActionRequest, ActionRequest>? change = null)
    {
        var request = new ActionRequest { Kind = kind };
        return change is null ? request : change(request);
    }

    private async Task<(ActionTargetState State, SapNode Node)> StateAsync(string inner, ActionRequest request)
    {
        var node = await NodeAsync(inner);
        return (await new SapActionableDriver(_h.Driver).ReadStateAsync(node, request, Ct), node);
    }

    private SapActionExecutor Executor(TimeSpan? returnDeadline = null) => new(_h.Driver, returnDeadline: returnDeadline);

    private async Task<ActionExecution> ExecuteAsync(SapNode node, ActionRequest request, TimeSpan? returnDeadline = null)
    {
        var state = await new SapActionableDriver(_h.Driver).ReadStateAsync(node, request, Ct);
        Assert.NotNull(state.SemanticMethod);
        return await Executor(returnDeadline).ExecuteAsync(node, request, new ActionPlan(ActionMode.Semantic, state.SemanticMethod!), Ct);
    }

    private void AssertOnlyCatalogueMembersChanged()
    {
        Assert.Empty(_h.World.Violations);
        Assert.Empty(_h.Factory.Violations);
        Assert.All(_h.World.Calls.Keys, member => Assert.True(SapMembers.IsAllowed(member, SapMemberUse.Read) || SapMembers.IsAllowed(member, SapMemberUse.Action), member));
    }

    [Theory]
    [InlineData("button[name=\"UIX-SAVE\"]", ActionKind.Click, SapActionMethods.Press)]
    [InlineData("button[name=\"UIX-SAVE\"]", ActionKind.Invoke, SapActionMethods.Press)]
    [InlineData("tab[name=\"TAB1\"]", ActionKind.Click, SapActionMethods.Select)]
    [InlineData("radio-button[name=\"UIX-MODE2\"]", ActionKind.Select, SapActionMethods.Select)]
    [InlineData("check-box[name=\"UIX-FLAG\"]", ActionKind.Click, SapActionMethods.SetSelected)]
    [InlineData("text-field[name=\"UIX-USER\"]", ActionKind.Click, SapActionMethods.SetFocus)]
    [InlineData("text-field[name=\"UIX-USER\"]", ActionKind.Type, SapActionMethods.SetText)]
    [InlineData("password-field", ActionKind.Type, SapActionMethods.SetText)]
    [InlineData("okcode-field", ActionKind.Type, SapActionMethods.SetText)]
    [InlineData("ctext-field[name=\"UIX-PLANT\"]", ActionKind.Focus, SapActionMethods.SetFocus)]
    [InlineData("main-window", ActionKind.SendKeys, SapActionMethods.SendVKey)]
    public void The_semantic_method_follows_the_role(string inner, ActionKind kind, string method)
    {
        var request = Request(kind, r => r with { Text = kind == ActionKind.Type ? "x" : null, Keys = kind == ActionKind.SendKeys ? Keys("Enter") : null });
        var facts = FactsFor(inner);
        Assert.Equal(method, SapActionableDriver.StateFor(facts, request).SemanticMethod);
    }

    /// <summary>Facts like the driver reads them, for the pure mapping (the window object is not a selector target).</summary>
    private static SapActionFacts FactsFor(string inner)
    {
        var role = inner.Split('[')[0];
        var type = role switch
        {
            "button" => "GuiButton",
            "tab" => "GuiTab",
            "radio-button" => "GuiRadioButton",
            "check-box" => "GuiCheckBox",
            "text-field" => "GuiTextField",
            "ctext-field" => "GuiCTextField",
            "password-field" => "GuiPasswordField",
            "okcode-field" => "GuiOkCodeField",
            "main-window" => "GuiMainWindow",
            _ => "GuiLabel",
        };
        return new SapActionFacts(SapHandleKind.Component, role, type, Changeable: true, IsSensitive: role == "password-field", null,
            new NodeBounds(10, 10, 100, 20), false, false, true, 4711, SapHarness.MainHwnd);
    }

    [Fact]
    public void State_marks_the_ok_code_field_the_password_and_read_only_fields()
    {
        var type = Request(ActionKind.Type, r => r with { Text = "/nSE16" });
        Assert.True(SapActionableDriver.StateFor(FactsFor("okcode-field"), type).IsCommandField);
        Assert.False(SapActionableDriver.StateFor(FactsFor("text-field"), type).IsCommandField);
        Assert.True(SapActionableDriver.StateFor(FactsFor("password-field"), type).IsSensitive);

        var append = SapActionableDriver.StateFor(FactsFor("password-field"), type with { Replace = false });
        Assert.Null(append.SemanticMethod);
        Assert.Contains("appended", append.UnsupportedDetail, StringComparison.Ordinal);

        var readOnly = FactsFor("text-field") with { Changeable = false };
        var state = SapActionableDriver.StateFor(readOnly, type);
        Assert.False(state.IsEditable);
        Assert.True(state.IsEnabled); // a read-only field can still take the focus; type needs IsEditable
        Assert.Null(state.SemanticMethod);
        Assert.False(state.SemanticMayBlock);
        Assert.False(state.CanScrollIntoView);

        // only one named key; it goes to the element's window
        var keys = Request(ActionKind.SendKeys, r => r with { Keys = Keys("Enter") });
        Assert.Equal(SapActionMethods.SendVKey, SapActionableDriver.StateFor(FactsFor("text-field"), keys).SemanticMethod);
        Assert.Null(SapActionableDriver.StateFor(FactsFor("main-window"), keys with { Keys = Keys("Ctrl+A") }).SemanticMethod);
        Assert.Null(SapActionableDriver.StateFor(FactsFor("main-window"), keys with { Keys = Keys("Enter Enter") }).SemanticMethod);
    }

    [Theory]
    [InlineData("Enter", 0)]
    [InlineData("F1", 1)]
    [InlineData("F3", 3)]
    [InlineData("F12", 12)]
    [InlineData("Shift+F1", 13)]
    [InlineData("Shift+F12", 24)]
    [InlineData("Ctrl+F1", 25)]
    [InlineData("Ctrl+F12", 36)]
    [InlineData("Ctrl+Shift+F5", 41)]
    public void Virtual_keys_follow_the_scripting_numbers(string keys, int vkey) =>
        Assert.Equal(vkey, SapVirtualKeys.Of(Keys(keys)));

    [Theory]
    [InlineData("A")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Escape")]
    [InlineData("F5 F5")]
    [InlineData("Tab")]
    public void Other_keys_have_no_virtual_key(string keys) => Assert.Null(SapVirtualKeys.Of(Keys(keys)));

    [Fact]
    public async Task Reading_the_state_never_calls_an_action_member()
    {
        foreach (var inner in new[] { "button[name=\"UIX-SAVE\"]", "password-field", "okcode-field", "combo-box", "check-box" })
        {
            await StateAsync(inner, Request(ActionKind.Click));
            await StateAsync(inner, Request(ActionKind.Type, r => r with { Text = "x" }));
        }

        Assert.DoesNotContain(_h.World.Calls.Keys, m => SapMembers.Action.Contains(m) && !SapMembers.Read.Contains(m));
        Assert.Empty(_h.World.Actions);
        AssertOnlyCatalogueMembersChanged();
    }

    [Fact]
    public async Task Press_select_toggle_and_focus_carry_out_one_call_each()
    {
        await ExecuteAsync(await NodeAsync("button[name=\"UIX-SAVE\"]"), Request(ActionKind.Click));
        await ExecuteAsync(await NodeAsync("radio-button[name=\"UIX-MODE2\"]"), Request(ActionKind.Select));
        var toggle = await ExecuteAsync(await NodeAsync("check-box[name=\"UIX-FLAG\"]"), Request(ActionKind.Click));
        Assert.True(toggle.Verified);
        await ExecuteAsync(await NodeAsync("text-field[name=\"UIX-USER\"]"), Request(ActionKind.Focus));

        Assert.Equal(
            ["press wnd[0]/usr/btnUIX-SAVE", "select wnd[0]/usr/radUIX-MODE2", "selected wnd[0]/usr/chkUIX-FLAG False", "focus wnd[0]/usr/txtUIX-USER"],
            _h.World.Actions);
        AssertOnlyCatalogueMembersChanged();
    }

    [Fact]
    public async Task Typing_sets_the_text_and_checks_it_appending_reads_the_old_value()
    {
        var user = await NodeAsync("text-field[name=\"UIX-USER\"]");
        var replaced = await ExecuteAsync(user, Request(ActionKind.Type, r => r with { Text = "bob" }));
        Assert.True(replaced.Verified);
        var appended = await ExecuteAsync(await NodeAsync("text-field[name=\"UIX-USER\"]"), Request(ActionKind.Type, r => r with { Text = "by", Replace = false }));
        Assert.True(appended.Verified);
        Assert.Equal(["text wnd[0]/usr/txtUIX-USER len=3", "text wnd[0]/usr/txtUIX-USER len=5"], _h.World.Actions);
        Assert.DoesNotContain(_h.World.Actions, a => a.Contains("bob", StringComparison.Ordinal));

        var readOnly = await NodeAsync("text-field[name=\"UIX-DESC\"]");
        var state = await new SapActionableDriver(_h.Driver).ReadStateAsync(readOnly, Request(ActionKind.Type, r => r with { Text = "x" }), Ct);
        Assert.False(state.IsEditable);
        AssertOnlyCatalogueMembersChanged();
    }

    [Fact]
    public async Task A_password_is_written_but_never_read_back()
    {
        var password = await NodeAsync("password-field");
        var request = Request(ActionKind.Type, r => r with { Text = "N3u-Geheim", Sensitive = true });
        var result = await ExecuteAsync(password, request);
        Assert.Null(result.Verified);
        Assert.Equal(["text wnd[0]/usr/pwdUIX-PASS len=10"], _h.World.Actions);
        Assert.Empty(_h.World.Violations); // the fake reports every read of the password's Text

        // The guard saw a normal field: nothing is typed into a field that is a password field.
        await Assert.ThrowsAsync<ElementStaleException>(() =>
            Executor().ExecuteAsync(password, request with { Sensitive = false }, new ActionPlan(ActionMode.Semantic, SapActionMethods.SetText), Ct).AsTask());
        Assert.Single(_h.World.Actions);
        Assert.Equal(new FieldValue(false, null, Sensitive: true), await new SapActionableDriver(_h.Driver).ReadValueAsync(password, Ct));
        Assert.Equal(FieldValue.Of("alice"), await new SapActionableDriver(_h.Driver).ReadValueAsync(await NodeAsync("text-field[name=\"UIX-USER\"]"), Ct));
        Assert.Empty(_h.World.Violations);
    }

    [Fact]
    public async Task Combo_entries_grid_cells_and_rows_and_window_keys()
    {
        var combo = await NodeAsync("combo-box");
        Assert.True((await ExecuteAsync(combo, Request(ActionKind.Select, r => r with { ItemText = "English" }))).Verified);
        Assert.True((await ExecuteAsync(await NodeAsync("combo-box"), Request(ActionKind.Select, r => r with { ItemNth = 3 }))).Verified);
        await Assert.ThrowsAsync<ActionNotActionableException>(() =>
            Executor().ExecuteAsync(combo, Request(ActionKind.Select, r => r with { ItemText = "Klingonisch" }), new ActionPlan(ActionMode.Semantic, SapActionMethods.SetKey), Ct).AsTask());

        var cell = await NodeAsync("grid-view >> sap::cell[row=\"2\", column=\"MAKTX\"]");
        await ExecuteAsync(cell, Request(ActionKind.Select));
        await ExecuteAsync(await NodeAsync("grid-view > sap::row[row=\"3\"]"), Request(ActionKind.Select));

        // A loaded table-control cell is a real component: click/focus = SetFocus, type = Text; its rows have no semantic selection.
        var tableCell = await NodeAsync("table-control >> sap::cell[row=\"2\", column=\"MAKTX\"]");
        Assert.Equal(SapActionMethods.SetFocus, (await new SapActionableDriver(_h.Driver).ReadStateAsync(tableCell, Request(ActionKind.Click), Ct)).SemanticMethod);
        await ExecuteAsync(tableCell, Request(ActionKind.Click));
        Assert.True((await ExecuteAsync(tableCell, Request(ActionKind.Type, r => r with { Text = "Neu" }))).Verified);
        var tableRow = await NodeAsync("table-control > sap::row[row=\"2\"]");
        Assert.Null((await new SapActionableDriver(_h.Driver).ReadStateAsync(tableRow, Request(ActionKind.Select), Ct)).SemanticMethod);

        var path = await _h.Driver.GetPathAsync(cell.Handle, Ct);
        var window = path.Single(n => n.Info?.Role == SapVocabulary.MainWindowRole);
        var f3 = Request(ActionKind.SendKeys, r => r with { Keys = Keys("F3") });
        Assert.Equal(SapActionMethods.SendVKey, (await new SapActionableDriver(_h.Driver).ReadStateAsync(window, f3, Ct)).SemanticMethod);
        await ExecuteAsync(window, f3);
        await ExecuteAsync(await NodeAsync("ctext-field[name=\"UIX-PLANT\"]"), Request(ActionKind.SendKeys, r => r with { Keys = Keys("Shift+F2") }));

        Assert.Equal(["key wnd[0]/usr/cmbUIX-LANG EN", "key wnd[0]/usr/cmbUIX-LANG FR"], _h.World.Actions.Take(2));
        Assert.Contains("focus wnd[0]/usr/tblUIX-TABLE/txtMAKTX[1,2]", _h.World.Actions);
        Assert.Contains("text wnd[0]/usr/tblUIX-TABLE/txtMAKTX[1,2] len=3", _h.World.Actions);
        Assert.Contains(_h.World.Actions, a => a.StartsWith("cell ", StringComparison.Ordinal) && a.EndsWith(" 2 MAKTX", StringComparison.Ordinal));
        Assert.Contains(_h.World.Actions, a => a.StartsWith("rows ", StringComparison.Ordinal) && a.EndsWith(" 3", StringComparison.Ordinal));
        Assert.Equal(["vkey wnd[0] 3", "vkey wnd[0] 14"], _h.World.Actions.TakeLast(2));
        AssertOnlyCatalogueMembersChanged();
    }

    // ---- review S30b: regressions ----

    [Fact]
    public async Task Additive_grid_row_selection_reads_the_selected_rows_first()
    {
        await ExecuteAsync(await NodeAsync("grid-view > sap::row[row=\"3\"]"), Request(ActionKind.Select));
        await ExecuteAsync(await NodeAsync("grid-view > sap::row[row=\"5\"]"), Request(ActionKind.Select, r => r with { Additive = true }));
        Assert.Equal(["rows wnd[0]/usr/cntlUIX-GRID/shellcont/shell 3", "rows wnd[0]/usr/cntlUIX-GRID/shellcont/shell 3,5"], _h.World.Actions);
        AssertOnlyCatalogueMembersChanged();
    }

    [Fact]
    public async Task Errors_after_the_dispatch_never_look_like_an_action_that_was_not_sent()
    {
        // The re-read fails because the action changed the screen: the action counts as sent, just unverified.
        _h.World.Find("wnd[0]/usr/chkUIX-FLAG")!.OnAction = (_, _) => _h.World.SwitchScreen(200);
        var toggled = await ExecuteAsync(await NodeAsync("check-box[name=\"UIX-FLAG\"]"), Request(ActionKind.Click));
        Assert.Null(toggled.Verified);
        Assert.False(toggled.Dispatched);
        _h.World.SwitchScreen(100);

        // SAP fails the mutating call itself: ActionFailed with partial = true, not ElementStale/Timeout.
        _h.World.Find("wnd[0]/usr/btnUIX-SAVE")!.OnAction = (_, _) => throw new SapFakeException(SapFakeException.DispException, "server error");
        var save = await NodeAsync("button[name=\"UIX-SAVE\"]");
        var failed = await Assert.ThrowsAsync<ActionFailedException>(() =>
            Executor().ExecuteAsync(save, Request(ActionKind.Click), new ActionPlan(ActionMode.Semantic, SapActionMethods.Press), Ct).AsTask());
        Assert.True(failed.Partial);
        Assert.Equal("driverError", failed.Reason);
    }

    [Fact]
    public async Task Focus_before_hardware_input_works_for_grid_and_table_control_cells()
    {
        var gridCell = await NodeAsync("grid-view >> sap::cell[row=\"2\", column=\"MAKTX\"]");
        var tableCell = await NodeAsync("table-control >> sap::cell[row=\"2\", column=\"MAKTX\"]");
        Assert.True(await Executor().FocusAsync(gridCell, Ct));
        Assert.True(await Executor().FocusAsync(tableCell, Ct));
        Assert.Equal(["cell wnd[0]/usr/cntlUIX-GRID/shellcont/shell 2 MAKTX", "focus wnd[0]/usr/tblUIX-TABLE/txtMAKTX[1,2]"], _h.World.Actions);
    }

    [Fact]
    public async Task Loaded_grid_cells_are_visible_through_the_grid_but_have_no_hardware_point()
    {
        var cell = await NodeAsync("grid-view >> sap::cell[row=\"2\", column=\"MAKTX\"]");
        var grid = await NodeAsync("grid-view");
        foreach (var kind in new[] { ActionKind.Click, ActionKind.SendKeys })
        {
            var state = await new SapActionableDriver(_h.Driver).ReadStateAsync(cell, Request(kind, r => r with { Keys = kind == ActionKind.SendKeys ? Keys("F2") : null }), Ct);
            Assert.False(state.IsOffscreen);
            Assert.Equal(grid.Info!.Bounds, state.Bounds);
            Assert.False(state.HardwarePossible);
            Assert.NotNull(state.SemanticMethod);
        }
    }

    [Fact]
    public async Task Table_control_cells_use_the_row_relative_to_the_first_visible_one_and_any_column_case()
    {
        _h.World.Find("wnd[0]/usr/tblUIX-TABLE")!.FirstVisibleRow = 3;
        var cell = await NodeAsync("table-control >> sap::cell[row=\"4\", column=\"MAKTX\"]");
        Assert.True((await ExecuteAsync(cell, Request(ActionKind.Type, r => r with { Text = "X" }))).Verified);
        var lower = await _h.Driver.DescribeAsync(cell.Handle with { Column = "maktx" }, Ct);
        await ExecuteAsync(lower, Request(ActionKind.Click));
        Assert.Equal(["text wnd[0]/usr/tblUIX-TABLE/txtMAKTX[1,1] len=1", "focus wnd[0]/usr/tblUIX-TABLE/txtMAKTX[1,1]"], _h.World.Actions);
    }

    [Fact]
    public async Task Combo_entries_are_found_by_text_first_then_by_key()
    {
        await ExecuteAsync(await NodeAsync("combo-box"), Request(ActionKind.Select, r => r with { ItemText = "FR" }));
        await ExecuteAsync(await NodeAsync("combo-box"), Request(ActionKind.Select, r => r with { ItemText = "English" }));
        Assert.Equal(["key wnd[0]/usr/cmbUIX-LANG FR", "key wnd[0]/usr/cmbUIX-LANG EN"], _h.World.Actions);
    }

    [Fact]
    public async Task A_server_round_trip_is_dispatched_after_one_second_and_the_session_is_busy_meanwhile()
    {
        _h.World.SlowActionMs = 1500;
        var slow = await NodeAsync("button[name=\"UIX-SLOW\"]");
        var result = await ExecuteAsync(slow, Request(ActionKind.Click), returnDeadline: TimeSpan.FromMilliseconds(300));
        Assert.True(result.Dispatched);
        Assert.Contains(SapActionExecutor.TargetBusy, result.Warnings ?? []);

        // Meanwhile the session is busy: reads fail fast (nothing is called on the busy session).
        var user = await NodeAsync2();
        Assert.Null(user);
        await Task.Delay(1600, Ct);
        Assert.NotNull(await NodeAsync2());
        Assert.Equal(["press wnd[0]/usr/btnUIX-SLOW"], _h.World.Actions);
        AssertOnlyCatalogueMembersChanged();

        async Task<SapNode?> NodeAsync2()
        {
            var r = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze("window >> sap::text-field[name=\"UIX-USER\"]", _h.Drivers).Ast!, _h.Drivers, MatchOptions.Default, Ct);
            return r.Matches.Count == 1 ? (SapNode)r.Matches[0] : null;
        }
    }

    [Fact]
    public async Task Without_a_valid_grant_no_action_member_can_be_called()
    {
        var save = await NodeAsync("button[name=\"UIX-SAVE\"]");
        var revoked = new SapActionGrant();
        revoked.Revoke();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => _h.Driver.ActAsync(
            save.Handle, new SapActionCommand(SapActionMethods.Press), revoked, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), Ct));
        Assert.Contains("grant", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_h.World.Actions);
    }

    [Fact]
    public void The_command_never_shows_the_text()
    {
        var command = SapActionExecutor.CommandFor(Request(ActionKind.Type, r => r with { Text = "Geheim-123" }), SapActionMethods.SetText);
        Assert.DoesNotContain("Geheim", command.ToString(), StringComparison.Ordinal);
        Assert.Equal(-1, new SapActionCommand(SapActionMethods.Press).VKey);
    }
}
