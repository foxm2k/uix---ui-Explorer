using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Driver.Sap.Tests.Fakes;
using Uix.Platform.Windows;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests;

/// <summary>AK-S1 (S30a): the driver against <see cref="FakeSapGuiApi"/> – vocabulary, identity, screens, tables, password, busy.</summary>
public sealed class SapDriverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Root_children_are_the_window_objects_of_the_sap_windows()
    {
        using var h = new SapHarness();
        var roots = await h.Driver.GetChildrenAsync(SapHandle.DriverRoot, Ct);

        var main = Assert.Single(roots);
        Assert.Equal("main-window", main.Role);
        Assert.True(main.IsEntryRoot);
        Assert.Equal(SapHarness.MainHwnd, main.NativeWindow);
        Assert.Equal("wnd[0]", main.Handle.Id);
        Assert.Equal("/app/con[0]/ses[0]", main.Handle.SessionPath);
        Assert.Equal(SapFakeWorld.MainProgram, main.Handle.Program);
        Assert.Equal(100, main.Handle.Screen);
        Assert.Equal(new NodeBounds(100, 100, 800, 600), main.Bounds);
        AssertClean(h);
    }

    [Fact]
    public async Task Selectors_find_components_by_role_and_keys()
    {
        using var h = new SapHarness();
        var user = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        Assert.Equal("alice", user.GetAttribute("text"));
        Assert.Equal("wnd[0]/usr/txtUIX-USER", user.GetAttribute("id"));
        Assert.Equal("GuiTextField", user.GetAttribute("type"));
        Assert.Equal("saplogon.exe", user.GetAttribute("process"));
        Assert.Equal(new NodeBounds(220, 200, 150, 20), user.Bounds);

        // The selector may start with sap:: (desktop host) as well.
        Assert.Single(await MatchAsync(h, ">> sap::text-field[name=\"UIX-USER\"]"));
        Assert.Empty(await MatchAsync(h, "sap::text-field")); // without >> only top-level windows, and SAP content is never one
        Assert.Single(await MatchAsync(h, "window > sap::user-area > sap::text-field[id=\"wnd[0]/usr/txtUIX-USER\"]"));

        Assert.Single(await MatchAsync(h, "window >> sap::password-field"));
        Assert.Single(await MatchAsync(h, "window >> sap::ctext-field[tooltip=\"Plant (F4 help)\"]"));
        Assert.Single(await MatchAsync(h, "window >> sap::okcode-field"));
        Assert.Single(await MatchAsync(h, "window >> sap::grid-view[subtype=\"GridView\"]"));
        Assert.Single(await MatchAsync(h, "window >> sap::table-control[name=\"UIX-TABLE\"]"));
        Assert.Equal(2, (await MatchAsync(h, "window >> sap::tab")).Count);
        Assert.Equal(2, (await MatchAsync(h, "window >> sap::radio-button")).Count);
        Assert.Single(await MatchAsync(h, "window >> sap::check-box[text=\"Test run\"]"));
        Assert.Single(await MatchAsync(h, "window >> sap::combo-box"));
        Assert.Single(await MatchAsync(h, "window >> sap::button[iconname=\"B_OKAY\"]"));
        Assert.Single(await MatchAsync(h, "window >> sap::statusbar[text=\"Ready\"]"));
        Assert.Single(await MatchAsync(h, "window >> sap::titlebar"));
        Assert.Single(await MatchAsync(h, "window >> sap::menubar > sap::menu[text=\"System\"]"));
        Assert.Equal(2, (await MatchAsync(h, "window >> sap::toolbar")).Count);
        Assert.Single(await MatchAsync(h, "window >> sap::ctext-field[type=\"GuiCTextField\"]"));
        Assert.Equal(2, (await MatchAsync(h, "window >> sap::button[text=\"Help\"]")).Count);
        Assert.Single(await MatchAsync(h, "window >> sap::simple-container >> sap::text-field[name=\"UIX-NOTE\"]"));
        AssertClean(h);
    }

    [Fact]
    public async Task Coordinates_are_calibrated_per_window()
    {
        // SAP reports logical pixels of a 150 % display: SAP width 800 = 1200 physical pixels.
        using var h = new SapHarness(coordinateScale: 1.5, bounds: new NodeBounds(150, 90, 1200, 900));
        var user = Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        Assert.Equal(new NodeBounds(150 + 180, 90 + 150, 225, 30), user.Bounds);

        var hit = await h.Driver.FromPointAsync(150 + 180 + 10, 90 + 150 + 10, Ct);
        Assert.Equal("wnd[0]/usr/txtUIX-USER", hit?.Handle.Id);
    }

    [Fact]
    public async Task Another_screen_makes_elements_stale()
    {
        using var h = new SapHarness();
        var user = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        h.World.SwitchScreen(200);

        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.DescribeAsync(user.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.GetPropertiesAsync(user.Handle, Ct));

        var again = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        Assert.Equal("bob", again.GetAttribute("text"));
        Assert.Equal(user.Handle.Id, again.Handle.Id);
        Assert.NotEqual(user.Identity, again.Identity);
        AssertClean(h);
    }

    [Fact]
    public async Task Grid_rows_beyond_the_loaded_range_are_offscreen_without_cells()
    {
        using var h = new SapHarness();
        var rows = await MatchAsync(h, "window >> sap::grid-view > sap::row");
        Assert.Equal(100, rows.Count);
        Assert.All(rows.Take(10), r => Assert.False(r.IsOffscreen));
        Assert.All(rows.Skip(10), r => Assert.True(r.IsOffscreen));

        var result = await MatchFullAsync(h, "window >> sap::grid-view >> sap::cell[column=\"MATNR\"]");
        Assert.Equal(10, result.Matches.Count);
        Assert.Equal("G-0000", result.Matches[0].GetAttribute("text"));
        Assert.Equal("9", result.Matches[9].GetAttribute("row"));
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("not loaded", StringComparison.Ordinal));

        var cell = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::grid-view >> sap::cell[row=\"3\", column=\"MENGE\"]"));
        Assert.Equal("9", cell.GetAttribute("text"));
        var described = await h.Driver.DescribeAsync(cell.Handle, Ct);
        Assert.Equal(cell.Identity, described.Identity);

        Assert.Empty(h.World.Actions); // never scrolled, never selected
        AssertClean(h);
    }

    [Fact]
    public async Task Table_control_cells_have_texts_and_rectangles()
    {
        using var h = new SapHarness();
        var cell = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::table-control >> sap::cell[row=\"2\", column=\"MAKTX\"]"));
        Assert.Equal("Material 2", cell.GetAttribute("text"));
        Assert.Equal(new NodeBounds(100 + 500 + 5 + 120, 100 + 100 + 25 + 40, 115, 18), cell.Bounds);
        Assert.Empty(await MatchAsync(h, "window >> sap::table-control >> sap::cell[row=\"7\"]")); // not loaded: no cells
        var row = Assert.Single(await MatchAsync(h, "window >> sap::table-control > sap::row[row=\"7\"]"));
        Assert.True(row.IsOffscreen);

        var hit = await h.Driver.FromPointAsync(cell.Bounds!.Value.X + 5, cell.Bounds.Value.Y + 5, Ct);
        Assert.Equal(cell.Identity, hit?.Identity);
        AssertClean(h);
    }

    [Fact]
    public async Task The_password_is_never_read()
    {
        using var h = new SapHarness();
        var password = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::password-field[name=\"UIX-PASS\"]"));
        Assert.Null(password.GetAttribute("text"));
        Assert.True(password.Info!.IsSensitive);

        var properties = await h.Driver.GetPropertiesAsync(password.Handle, Ct);
        Assert.Contains(properties, p => p.Name == "IsPassword" && p.Value == "true");
        var snapshot = await h.Driver.GetSubtreeAsync(SapHandle.DriverRoot, includeOffscreen: true, maxNodes: 5000, Ct);
        var everything = string.Join("\n", Flatten(snapshot.Root).SelectMany(n => new[] { n.Node.Info?.Text, n.Node.Info?.Name, n.Node.Info?.Tooltip }))
            + string.Join("\n", properties.Select(p => p.Value));
        Assert.DoesNotContain(SapFakeWorld.Secret, everything, StringComparison.Ordinal);

        // Filtering on text never reads it either, and the hit test on the field reports it without its text.
        Assert.Empty(await MatchAsync(h, $"window >> sap::password-field[text=\"{SapFakeWorld.Secret}\"]"));
        var hit = await h.Driver.FromPointAsync(220 + 5, 225 + 5, Ct);
        Assert.Equal("password-field", hit?.Role);
        Assert.Null(hit?.GetAttribute("text"));
        AssertClean(h);
    }

    [Fact]
    public async Task A_busy_session_is_skipped_and_never_read()
    {
        using var h = new SapHarness();
        var user = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        h.World.Session.Busy = true;

        var result = await MatchFullAsync(h, "window >> sap::text-field");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("busy (server round trip)", StringComparison.Ordinal));
        var busy = await Assert.ThrowsAsync<SapBusyException>(() => h.Driver.DescribeAsync(user.Handle, Ct));
        Assert.Contains("busy", busy.Message, StringComparison.Ordinal);
        Assert.Null(await h.Driver.FromPointAsync(225, 205, Ct)); // the window's session is busy: nothing to hit

        h.World.Session.Busy = false;
        Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        AssertClean(h);
    }

    [Fact]
    public async Task A_connection_disabled_by_the_server_is_named()
    {
        using var h = new SapHarness();
        h.World.Connection.DisabledByServer = true;
        var result = await MatchFullAsync(h, "window >> sap::text-field");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("sapgui/user_scripting", StringComparison.Ordinal));
        // Content that exists but cannot be read is a PartialResult (as for web, SPEC-PHASE6 §5.3/§11.7), not "no content".
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("sapgui/user_scripting", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.NoForeignContent);
        AssertClean(h);
    }

    [Fact]
    public async Task A_hung_sap_window_fails_fast_without_a_com_call()
    {
        using var h = new SapHarness();
        h.Platform.Windows[SapHarness.MainHwnd].Response = WindowResponse.NotResponding;

        var result = await MatchFullAsync(h, "window >> sap::text-field");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("does not respond", StringComparison.Ordinal));
        var handle = new SapHandle(SapHandleKind.Component, SapHarness.Pid, SapHarness.MainHwnd, "/app/con[0]/ses[0]", "wnd[0]/usr/txtUIX-USER", SapFakeWorld.MainProgram, 100);
        await Assert.ThrowsAnyAsync<TimeoutException>(() => h.Driver.DescribeAsync(handle, Ct));
        Assert.Equal(0, h.Factory.TotalCalls);
    }

    [Fact]
    public async Task A_hanging_call_is_abandoned_by_the_watchdog_and_the_lane_recovers()
    {
        using var h = new SapHarness(new SapOptions { CallTimeout = TimeSpan.FromMilliseconds(300), SearchTimeout = TimeSpan.FromMilliseconds(300), StatusCacheTime = TimeSpan.Zero });
        var user = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
        h.Factory.DelayMember = "Tooltip";
        h.Factory.DelayMs = 1500;
        await Assert.ThrowsAnyAsync<TimeoutException>(() => h.Driver.DescribeAsync(user.Handle, Ct));
        h.Factory.DelayMs = 0;

        var again = await h.Driver.DescribeAsync(user.Handle, Ct);
        Assert.Equal("alice", again.GetAttribute("text"));
        Assert.True(h.Driver.AbandonedWorkers >= 1);
        await Task.Delay(1500, Ct); // the abandoned worker finishes and releases its apartment on its own thread
        Assert.Empty(h.Factory.Violations);
    }

    [Fact]
    public async Task The_modal_window_is_its_own_entry_root()
    {
        using var h = new SapHarness();
        h.OpenModal();
        var roots = await h.Driver.GetChildrenAsync(SapHandle.DriverRoot, Ct);
        Assert.Equal(["modal-window", "main-window"], roots.Select(r => r.Role));
        Assert.Equal(SapHarness.ModalHwnd, roots[0].NativeWindow);

        var yes = (SapNode)Assert.Single(await MatchAsync(h, "window[name=\"Confirm\"] >> sap::button[text=\"Yes\"]"));
        Assert.Equal("wnd[1]/tbar[0]/btn[0]", yes.Handle.Id);
        Assert.Equal(new NodeBounds(300 + 10, 300 + 125, 80, 22), yes.Bounds);
        Assert.Empty(await MatchAsync(h, "window[name=\"Uix SAP TestApp\"] >> sap::button[text=\"Yes\"]"));

        h.World.CloseModal();
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.DescribeAsync(yes.Handle, Ct));
        AssertClean(h);
    }

    [Fact]
    public async Task Paths_and_hit_tests_reach_components_tables_and_grids()
    {
        using var h = new SapHarness();
        var note = (SapNode)Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-NOTE\"]"));
        var path = await h.Driver.GetPathAsync(note.Handle, Ct);
        Assert.Equal(["sap", "main-window", "user-area", "tab-strip", "tab", "simple-container", "text-field"], path.Select(p => p.Role));
        Assert.Equal(note.Identity, path[^1].Identity);

        var grid = await h.Driver.FromPointAsync(100 + 400, 100 + 450, Ct);
        Assert.Equal("grid-view", grid?.Role);
        var save = await h.Driver.FromPointAsync(100 + 310, 100 + 180, Ct);
        Assert.Equal("wnd[0]/usr/btnUIX-SAVE", save?.Handle.Id);
        Assert.Null(await h.Driver.FromPointAsync(5, 5, Ct)); // no SAP window there
        var throughTab = await h.Driver.FromPointAsync(100 + 25, 100 + 285, Ct); // the page of a tab lies outside the tab's header
        Assert.Equal("wnd[0]/usr/tabsUIX-TABS/tabpTAB1/ssubSUB1/txtUIX-NOTE", throughTab?.Handle.Id);

        var children = await h.Driver.GetChildrenAsync(note.Handle, Ct);
        Assert.Empty(children);
        var row = (SapNode)(await MatchAsync(h, "window >> sap::table-control > sap::row"))[1];
        var cells = await h.Driver.GetChildrenAsync(row.Handle, Ct);
        Assert.Equal(["MATNR", "MAKTX"], cells.Select(c => c.GetAttribute("column")));
        var cellPath = await h.Driver.GetPathAsync(cells[1].Handle, Ct);
        Assert.Equal(["sap", "main-window", "user-area", "table-control", "row", "cell"], cellPath.Select(p => p.Role));
        AssertClean(h);
    }

    [Fact]
    public async Task The_generator_is_unique_for_every_named_component()
    {
        using var h = new SapHarness();
        var all = (await MatchAsync(h, "window >> sap::*")).Cast<SapNode>().Where(n => n.Handle.Kind == SapHandleKind.Component).ToArray();
        var named = all.Where(n => n.GetAttribute("name") is { Length: > 0 }).ToArray();
        Assert.True(named.Length >= 30, $"only {named.Length} named components");

        var failures = new List<string>();
        foreach (var node in all)
        {
            var result = await SelectorGenerator.GenerateAsync(node, h.Drivers, Ct);
            if (!result.Unique)
            {
                failures.Add($"{node.Handle.Id}: {result.Text}");
            }
            else if (node.GetAttribute("name") is { Length: > 0 } && !result.Text.Contains("name=", StringComparison.Ordinal))
            {
                failures.Add($"{node.Handle.Id} without name: {result.Text}");
            }
        }

        Assert.Empty(failures);
        var help = all.Single(n => n.Handle.Id.EndsWith("btnHELP2", StringComparison.Ordinal));
        Assert.Contains("id=\"wnd[0]/usr/btnHELP2\"", (await SelectorGenerator.GenerateAsync(help, h.Drivers, Ct)).Text, StringComparison.Ordinal);
        var cell = (await MatchAsync(h, "window >> sap::grid-view >> sap::cell[row=\"4\", column=\"MAKTX\"]")).Single();
        var cellSelector = await SelectorGenerator.GenerateAsync(cell, h.Drivers, Ct);
        Assert.True(cellSelector.Unique, cellSelector.Text);
        AssertClean(h);
    }

    [Fact]
    public async Task No_engine_in_the_rot_is_named_and_stale()
    {
        using var h = new SapHarness();
        h.Factory.RotPresent = false;
        var result = await MatchFullAsync(h, "window >> sap::text-field");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Running Object Table", StringComparison.Ordinal));
        var handle = new SapHandle(SapHandleKind.Component, SapHarness.Pid, SapHarness.MainHwnd, "/app/con[0]/ses[0]", "wnd[0]/usr/txtUIX-USER", SapFakeWorld.MainProgram, 100);
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.DescribeAsync(handle, Ct));

        h.Factory.RotPresent = true; // SAP GUI scripting switched on later: found without a restart
        Assert.Single(await MatchAsync(h, "window >> sap::text-field[name=\"UIX-USER\"]"));
    }

    [Fact]
    public async Task References_are_released_on_their_own_thread()
    {
        var h = new SapHarness();
        await MatchAsync(h, "window >> sap::*");
        await h.Driver.GetSubtreeAsync(SapHandle.DriverRoot, includeOffscreen: false, maxNodes: 5000, Ct);
        Assert.True(h.Driver.Diagnostics.Contexts >= 1);
        Assert.All(h.Factory.Created, a => Assert.True(a.LiveReferences <= 1, $"{a.LiveReferences} references kept")); // only the engine

        h.Dispose();
        Assert.Equal(0, h.Driver.Diagnostics.Contexts);
        Assert.Equal(0, h.Factory.LiveReferences);
        Assert.All(h.Factory.Created, a => Assert.True(a.Disposed));
        Assert.Equal(0, h.Driver.Diagnostics.WrongThread);
        Assert.Empty(h.Factory.Violations);
    }

    [Fact]
    public async Task Snapshot_subtree_hides_offscreen_rows_and_reads_in_one_call()
    {
        using var h = new SapHarness();
        var window = Assert.Single(await h.Driver.GetChildrenAsync(SapHandle.DriverRoot, Ct));
        var subtree = await h.Driver.GetSubtreeAsync(window.Handle, includeOffscreen: false, maxNodes: 5000, Ct);
        var nodes = Flatten(subtree.Root).ToArray();
        Assert.Equal(10, nodes.Count(n => n.Node.Role == "row" && n.Node.Handle.Id.EndsWith("shell", StringComparison.Ordinal)));
        Assert.Equal(5, nodes.Count(n => n.Node.Role == "row" && n.Node.Handle.Id.EndsWith("UIX-TABLE", StringComparison.Ordinal)));
        Assert.Contains(nodes, n => n.Node.Role == "cell" && n.Node.GetAttribute("text") == "G-0009");
        Assert.DoesNotContain(nodes, n => n.Node.IsOffscreen);
        Assert.False(subtree.Incomplete);
        AssertClean(h);
    }

    // ---- helpers ----

    internal static async Task<IReadOnlyList<INode>> MatchAsync(SapHarness h, string selector) => (await MatchFullAsync(h, selector)).Matches;

    internal static async Task<MatchResult> MatchFullAsync(SapHarness h, string selector)
    {
        var analysis = SelectorEngine.Analyze(selector, h.Drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
        return await SelectorMatcher.MatchAsync(analysis.Ast!, h.Drivers, MatchOptions.Default, Ct);
    }

    internal static IEnumerable<SapSubtreeNode> Flatten(SapSubtreeNode node) => node.Children.SelectMany(Flatten).Prepend(node);

    internal static void AssertClean(SapHarness h)
    {
        Assert.Empty(h.World.Violations);
        Assert.Empty(h.Factory.Violations);
        Assert.Equal(0, h.Driver.Diagnostics.WrongThread);
        Assert.All(h.World.Calls.Keys, member => Assert.True(Com.SapMembers.IsAllowed(member, Com.SapMemberUse.Read), $"{member} is not on the read allowlist"));
    }
}
