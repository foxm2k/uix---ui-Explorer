using System.Text.Json.Nodes;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Cdp.Actions;
using Uix.Driver.Cdp.Tests.Fakes;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// CDP actions (S21a, SPEC-PHASE4 §6.2, AK-C4) against the scripted browser: state, click (modifiers, double, right, offset, shadow
/// DOM, OOPIF, below the fold, covered), type (replace/append, secrets, shadow DOM, OOPIF), sendKeys, select, focus, a page that
/// stops answering, navigation. Deterministic, no browser.
/// </summary>
public sealed class CdpActionTests : IAsyncDisposable
{
    private readonly FakeWeb _web = FakeActionPage.Install(new FakeWeb());
    private readonly CdpActionableDriver _actionable;
    private readonly CdpActionExecutor _executor;

    public CdpActionTests()
    {
        _actionable = new CdpActionableDriver(_web.Driver);
        _executor = new CdpActionExecutor(_web.Driver) { DispatchTimeout = TimeSpan.FromMilliseconds(250), ReadTimeout = TimeSpan.FromMilliseconds(250) };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _web.Driver.DisposeAsync();

    private async Task<CdpNode> NodeAsync(string inner)
    {
        var parsed = SelectorEngine.Analyze($"{FakeActionPage.Window} >> cdp::{inner}", _web.Drivers);
        Assert.True(parsed.Ast is not null, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        return (CdpNode)Assert.Single((await SelectorMatcher.MatchAsync(parsed.Ast!, _web.Drivers, null, Ct)).Matches);
    }

    private Task<ActionTargetState> StateAsync(CdpNode node, ActionRequest request) => _actionable.ReadStateAsync(node, request, Ct).AsTask();

    private async Task<ActionExecution> RunAsync(CdpNode node, ActionRequest request)
    {
        var state = await StateAsync(node, request);
        Assert.NotNull(state.SemanticMethod);
        return await _executor.ExecuteAsync(node, request, new ActionPlan(ActionMode.Semantic, state.SemanticMethod!), Ct);
    }

    private FakePageEvent[] Events(params string[] kinds) => _web.Browser.Events.Where(e => kinds.Length == 0 || kinds.Contains(e.Kind)).ToArray();

    private static ActionRequest Click => new() { Kind = ActionKind.Click };

    private static ActionRequest Type(string text, bool replace = true) => new() { Kind = ActionKind.Type, Text = text, Replace = replace };

    private int Id(string id) => FakeActionPage.ById(_web, id).BackendNodeId;

    // ---- state ----

    [Fact]
    public async Task State_reports_enabled_editable_sensitive_and_the_semantic_method()
    {
        var go = await StateAsync(await NodeAsync("button[attr.id=\"go\"]"), Click);
        Assert.True(go.IsEnabled);
        Assert.False(go.IsEditable);
        Assert.False(go.IsOffscreen);
        Assert.Equal((CdpActionableDriver.InputMethod, true, false, FakeWeb.ProcessId, FakeWeb.Window), (go.SemanticMethod, go.SemanticTargetsPoint, go.SemanticMayBlock, go.ProcessId, go.TopLevelWindow));
        Assert.Equal((FakeActionPage.Url, FakeActionPage.Url), (go.PageUrl, go.DocumentUrl));
        Assert.Equal(new NodeBounds(120, 220, 200, 60), go.Bounds); // viewport (100, 200) + CSS · 2

        Assert.False((await StateAsync(await NodeAsync("button[attr.id=\"off\"]"), Click)).IsEnabled);
        Assert.False((await StateAsync(await NodeAsync("input[attr.id=\"ro\"]"), Type("x"))).IsEditable);
        var name = await StateAsync(await NodeAsync("input[attr.id=\"name\"]"), Type("x"));
        Assert.Equal((true, false, CdpActionableDriver.InsertTextMethod), (name.IsEditable, name.IsSensitive, name.SemanticMethod));
        Assert.True((await StateAsync(await NodeAsync("input[attr.id=\"pw\"]"), Type("x"))).IsSensitive);
        Assert.True((await StateAsync(await NodeAsync("input[attr.id=\"otp\"]"), Type("x"))).IsSensitive);
        Assert.True((await StateAsync(await NodeAsync("div[attr.id=\"ce\"]"), Type("x"))).IsEditable);

        var oop = await StateAsync(await NodeAsync("input[attr.id=\"oop-in\"]"), Type("x"));
        Assert.Equal((FakeActionPage.Url, FakeActionPage.FrameUrl), (oop.PageUrl, oop.DocumentUrl)); // both count for allowedOrigins

        var far = await StateAsync(await NodeAsync("button[attr.id=\"far\"]"), Click);
        Assert.True(far.IsOffscreen);
        Assert.True(far.CanScrollIntoView);

        var select = await StateAsync(await NodeAsync("select[attr.id=\"color\"]"), new ActionRequest { Kind = ActionKind.Select });
        Assert.Null(select.SemanticMethod);
        Assert.Contains("itemText", select.UnsupportedDetail, StringComparison.Ordinal);
        Assert.Equal(CdpActionableDriver.SelectOptionMethod,
            (await StateAsync(await NodeAsync("select[attr.id=\"color\"]"), new ActionRequest { Kind = ActionKind.Select, ItemText = "blau" })).SemanticMethod);

        Assert.Empty(_web.Browser.ActionMethods); // reading state never acts on the page
    }

    [Fact]
    public async Task Secret_values_are_never_kept_in_the_snapshot()
    {
        FakeActionPage.ById(_web, "pw").InputValue = "geheim-123";
        var pw = await NodeAsync("input[attr.id=\"pw\"]");
        Assert.Null(await _executor.ReadValueAsync(pw, Ct));
        Assert.Equal("alt", await _executor.ReadValueAsync(await NodeAsync("input[attr.id=\"name\"]"), Ct));
        var (_, snapshot, dom) = await _web.Driver.ResolveAsync(pw.Handle, TimeSpan.Zero, Ct);
        Assert.Null(dom.InputValue);
        Assert.DoesNotContain(snapshot.Document.Descendants(), n => n.InputValue == "geheim-123");
    }

    [Fact]
    public async Task Receives_events_checks_the_dom_hit_and_for_hardware_the_window()
    {
        var go = await NodeAsync("button[attr.id=\"go\"]");
        var state = await StateAsync(go, Click);
        var centre = ActionabilityRules.ClickPoint(state.Bounds!.Value, null)!.Value;
        Assert.True(await _actionable.ReceivesEventsAsync(go, state, centre, ActionMode.Semantic, Ct));

        var covered = await NodeAsync("button[attr.id=\"covered\"]");
        var coveredState = await StateAsync(covered, Click);
        Assert.False(await _actionable.ReceivesEventsAsync(covered, coveredState, ActionabilityRules.ClickPoint(coveredState.Bounds!.Value, null)!.Value, ActionMode.Semantic, Ct));

        _web.Host.RootProcessAtPoint = 4711; // another app's window lies over the browser
        Assert.True(await _actionable.ReceivesEventsAsync(go, state, centre, ActionMode.Semantic, Ct)); // page events do not care
        Assert.False(await _actionable.ReceivesEventsAsync(go, state, centre, ActionMode.Hardware, Ct));
    }

    // ---- click ----

    [Fact]
    public async Task Click_sends_mouse_events_to_the_page_under_a_grant()
    {
        var result = await RunAsync(await NodeAsync("button[attr.id=\"go\"]"), Click);
        Assert.False(result.Dispatched);
        Assert.Equal(
            [("mouseMoved", 0), ("mousePressed", Id("go")), ("mouseReleased", Id("go"))],
            Events().Select(e => (e.Kind, e.Kind == "mouseMoved" ? 0 : e.Node)));
        Assert.Equal([CdpMethods.InputDispatchMouseEvent], _web.Browser.ActionMethods.Distinct());
        var pressed = _web.Browser.Requests.First(r => r["params"]?["type"]?.GetValue<string>() == "mousePressed");
        Assert.Equal((60.0, 25.0), (pressed["params"]!["x"]!.GetValue<double>(), pressed["params"]!["y"]!.GetValue<double>())); // CSS pixels of the viewport
        Assert.Equal("PAGE1", _web.Browser.TargetOfSession(pressed["sessionId"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Double_right_click_with_modifiers_and_offset()
    {
        await RunAsync(await NodeAsync("button[attr.id=\"go\"]"), new ActionRequest
        {
            Kind = ActionKind.Click, Button = ClickButton.Right, ClickCount = 2, Modifiers = KeyModifiers.Ctrl | KeyModifiers.Shift, Offset = new ActionPoint(4, 6),
        });
        Assert.Equal(
            ["mousePressed right count=1 mod=10", "mouseReleased right count=1 mod=10", "mousePressed right count=2 mod=10", "mouseReleased right count=2 mod=10"],
            Events("mousePressed", "mouseReleased").Select(e => $"{e.Kind} {e.Detail}"));
        var pressed = _web.Browser.Requests.First(r => r["params"]?["type"]?.GetValue<string>() == "mousePressed");
        Assert.Equal((12.0, 13.0), (pressed["params"]!["x"]!.GetValue<double>(), pressed["params"]!["y"]!.GetValue<double>()));
    }

    [Fact]
    public async Task Clicks_reach_closed_shadow_roots_and_out_of_process_iframes_through_the_page_session()
    {
        await RunAsync(await NodeAsync("button[attr.data-testid=\"sh-btn\"]"), Click);
        await RunAsync(await NodeAsync("button[attr.id=\"oop-btn\"]"), Click);
        var releases = Events("mouseReleased");
        Assert.Equal([("PAGE1", Id("sh-btn")), ("OOP1", Id("oop-btn"))], releases.Select(e => (e.TargetId, e.Node)));
        Assert.All(_web.Browser.Requests.Where(r => r["method"]!.GetValue<string>() == CdpMethods.InputDispatchMouseEvent),
            r => Assert.Equal("PAGE1", _web.Browser.TargetOfSession(r["sessionId"]!.GetValue<string>())));
    }

    [Fact]
    public async Task Elements_below_the_fold_are_scrolled_into_view_first()
    {
        var far = await NodeAsync("button[attr.id=\"far\"]");
        await RunAsync(far, Click);
        Assert.Equal(["scroll", "mousePressed", "mouseReleased"], Events("scroll", "mousePressed", "mouseReleased").Select(e => e.Kind));
        Assert.Equal(Id("far"), Events("mouseReleased").Single().Node);
    }

    [Fact]
    public async Task A_covered_element_is_never_clicked()
    {
        var covered = await NodeAsync("button[attr.id=\"covered\"]");
        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(() => RunAsync(covered, Click));
        Assert.Equal("occluded", ex.Reason);
        Assert.Empty(_web.Browser.ActionMethods);
    }

    // ---- type ----

    [Fact]
    public async Task Type_replaces_by_select_all_and_delete_then_inserts_and_verifies()
    {
        var name = await NodeAsync("input[attr.id=\"name\"]");
        var result = await RunAsync(name, Type("neu"));
        Assert.True(result.Verified);
        Assert.Equal("neu", FakeActionPage.ById(_web, "name").InputValue);
        Assert.Equal(["focus", "rawKeyDown", "keyUp", "rawKeyDown", "keyUp", "insertText"], Events().Select(e => e.Kind));
        Assert.Contains("selectAll", Events("rawKeyDown")[0].Detail, StringComparison.Ordinal);

        var appended = await RunAsync(name, Type("!", replace: false));
        Assert.True(appended.Verified);
        Assert.Equal("neu!", FakeActionPage.ById(_web, "name").InputValue);
    }

    [Fact]
    public async Task Type_into_secret_fields_is_not_read_back()
    {
        var pw = await NodeAsync("input[attr.id=\"pw\"]");
        var result = await RunAsync(pw, Type("geheim-123") with { Sensitive = true }); // as the ActionService passes the guard's view
        Assert.Null(result.Verified);
        Assert.Equal("geheim-123", FakeActionPage.ById(_web, "pw").InputValue);
        Assert.Equal("len=10", Events("insertText").Single().Detail);
    }

    /// <summary>Review S21a: a field that turns secret after the guard's checks (e.g. type=password) gets nothing typed.</summary>
    [Fact]
    public async Task A_field_that_turned_secret_after_the_checks_gets_nothing()
    {
        var pw = await NodeAsync("input[attr.id=\"pw\"]");
        var ex = await Assert.ThrowsAsync<ElementStaleException>(() => RunAsync(pw, Type("geheim-123")));
        Assert.DoesNotContain("geheim", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_web.Browser.ActionMethods);
        Assert.Equal("", FakeActionPage.ById(_web, "pw").InputValue);
    }

    [Fact]
    public async Task Type_reaches_open_shadow_roots_and_out_of_process_iframes()
    {
        Assert.True((await RunAsync(await NodeAsync("input[attr.id=\"sh-in\"]"), Type("schatten"))).Verified);
        Assert.True((await RunAsync(await NodeAsync("input[attr.id=\"oop-in\"]"), Type("fremd"))).Verified);
        Assert.Equal(("schatten", "fremd"), (FakeActionPage.ById(_web, "sh-in").InputValue, FakeActionPage.ById(_web, "oop-in").InputValue));
        var focus = _web.Browser.Requests.Last(r => r["method"]!.GetValue<string>() == CdpMethods.DomFocus);
        Assert.Equal("OOP1", _web.Browser.TargetOfSession(focus["sessionId"]!.GetValue<string>())); // focus in the frame's own session
    }

    [Fact]
    public async Task A_single_line_field_drops_line_breaks_when_verifying()
    {
        Assert.True((await RunAsync(await NodeAsync("input[attr.id=\"name\"]"), Type("a\nb"))).Verified);
        Assert.Equal("ab", FakeActionPage.ById(_web, "name").InputValue);
    }

    // ---- sendKeys, select, focus ----

    [Fact]
    public async Task SendKeys_presses_modifiers_and_releases_them_in_reverse()
    {
        var keys = KeyChordParser.Parse("Ctrl+A Shift+X Enter").Sequence!;
        await RunAsync(await NodeAsync("input[attr.id=\"name\"]"), new ActionRequest { Kind = ActionKind.SendKeys, Keys = keys });
        Assert.Equal(
            [
                "rawKeyDown Control mod=2", "rawKeyDown a mod=2", "keyUp a mod=2", "keyUp Control mod=2",
                "rawKeyDown Shift mod=8", "keyDown X mod=8", "keyUp X mod=8", "keyUp Shift mod=8",
                "keyDown Enter mod=0", "keyUp Enter mod=0",
            ],
            Events("rawKeyDown", "keyDown", "keyUp").Select(e => $"{e.Kind} {e.Detail}"));
        Assert.Equal("altX", FakeActionPage.ById(_web, "name").InputValue); // Ctrl+A without the selectAll command only sends the key
    }

    [Fact]
    public async Task Select_uses_the_catalog_function_and_verifies_the_option()
    {
        var color = await NodeAsync("select[attr.id=\"color\"]");
        var result = await RunAsync(color, new ActionRequest { Kind = ActionKind.Select, ItemText = "blau" });
        Assert.True(result.Verified);
        var options = FakeActionPage.ById(_web, "color").Children;
        Assert.Equal([false, false, false, true], options.Select(o => o.Selected));
        Assert.Equal([CdpMethods.DomResolveNode, CdpMethods.RuntimeCallFunctionOn, CdpMethods.RuntimeReleaseObject], _web.Browser.ActionMethods);

        await RunAsync(color, new ActionRequest { Kind = ActionKind.Select, ItemNth = 1 });
        Assert.True(options[0].Selected);

        var disabled = await Assert.ThrowsAsync<ActionNotActionableException>(() => RunAsync(color, new ActionRequest { Kind = ActionKind.Select, ItemText = "lila" }));
        Assert.Equal("notEnabled", disabled.Reason);
        var missing = await Assert.ThrowsAsync<ActionNotActionableException>(() => RunAsync(color, new ActionRequest { Kind = ActionKind.Select, ItemText = "gelb" }));
        Assert.Equal("notFound", missing.Reason);
    }

    [Fact]
    public async Task Additive_select_keeps_the_selection_of_a_multiple_select()
    {
        Assert.True((await RunAsync(await NodeAsync("option[attr.id=\"multi-b\"]"), new ActionRequest { Kind = ActionKind.Select, Additive = true })).Verified);
        Assert.True(FakeActionPage.ById(_web, "multi-a").Selected);
        Assert.True(FakeActionPage.ById(_web, "multi-b").Selected);
    }

    [Fact]
    public async Task Focus_is_verified_through_the_accessibility_state()
    {
        var name = await NodeAsync("input[attr.id=\"name\"]");
        Assert.True((await RunAsync(name, new ActionRequest { Kind = ActionKind.Focus })).Verified);
        Assert.Equal([CdpMethods.DomFocus], _web.Browser.ActionMethods);
        Assert.True((await StateAsync(name, new ActionRequest { Kind = ActionKind.Focus })).HasFocus);
    }

    // ---- failures ----

    [Fact]
    public async Task A_page_that_stops_answering_after_the_press_counts_as_dispatched_and_the_button_is_released()
    {
        _web.AddBackgroundTab();
        _web.Browser.HangOn = (method, parameters) => method == CdpMethods.InputDispatchMouseEvent && parameters["type"]?.GetValue<string>() == "mousePressed";
        var go = await NodeAsync("button[attr.id=\"go\"]");
        var result = await RunAsync(go, Click);
        Assert.True(result.Dispatched);
        Assert.Equal([CdpActionExecutor.TargetBusy], result.Warnings);
        Assert.Contains(_web.Browser.Requests, r => r["params"]?["type"]?.GetValue<string>() == "mouseReleased"); // posted anyway (invariant 20)
        Assert.Single(_web.Browser.Requests, r => r["params"]?["type"]?.GetValue<string>() == "mousePressed"); // never retried (invariant 17)

        // Timeout only for this page: the other tab still answers.
        await Assert.ThrowsAnyAsync<TimeoutException>(() => StateAsync(go, Click));
        var parsed = SelectorEngine.Analyze($"{FakeActionPage.Window} >> cdp::button[attr.id=\"second-btn\"]", _web.Drivers);
        Assert.Single((await SelectorMatcher.MatchAsync(parsed.Ast!, _web.Drivers, null, Ct)).Matches);
    }

    /// <summary>Review S21a: a cancellation between press and release still sends the release, exactly once (invariant 20).</summary>
    [Fact]
    public async Task Cancelling_between_press_and_release_still_releases_the_button()
    {
        var go = await NodeAsync("button[attr.id=\"go\"]");
        var state = await StateAsync(go, Click);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _web.Browser.HangOn = (method, parameters) =>
        {
            if (parameters["type"]?.GetValue<string>() == "mousePressed")
            {
                cancel.Cancel(); // the client gives up right after the press reached the page
            }

            return false;
        };

        try
        {
            await _executor.ExecuteAsync(go, Click, new ActionPlan(ActionMode.Semantic, state.SemanticMethod!), cancel.Token);
        }
        catch (ActionFailedException ex)
        {
            Assert.Equal(("cancelled", true), (ex.Reason, ex.Partial));
        }

        Assert.Single(_web.Browser.Requests, r => r["params"]?["type"]?.GetValue<string>() == "mousePressed");
        Assert.Single(_web.Browser.Requests, r => r["params"]?["type"]?.GetValue<string>() == "mouseReleased");
    }

    [Fact]
    public async Task A_navigation_makes_the_element_stale_before_anything_is_sent()
    {
        var go = await NodeAsync("button[attr.id=\"go\"]");
        var state = await StateAsync(go, Click);
        _web.Page.LoaderId = "L2"; // the page navigated
        await Assert.ThrowsAsync<ElementStaleException>(() => _executor.ExecuteAsync(go, Click, new ActionPlan(ActionMode.Semantic, state.SemanticMethod!), Ct).AsTask());
        Assert.Empty(_web.Browser.ActionMethods);
    }

    [Fact]
    public async Task Grants_are_per_page_and_end_with_the_action()
    {
        var go = await NodeAsync("button[attr.id=\"go\"]");
        var (browser, snapshot, _) = await _web.Driver.ResolveAsync(go.Handle, TimeSpan.Zero, Ct);
        var session = await browser.SessionAsync(snapshot.Page.TargetId, Ct);
        using var grant = browser.Grant(session);
        await browser.SendActionAsync(grant, CdpMethods.DomFocus, new JsonObject { ["backendNodeId"] = Id("name") }, session, Ct);
        var frameSession = _web.Browser.Requests
            .Select(r => r["sessionId"]?.GetValue<string>())
            .First(s => s is not null && _web.Browser.TargetOfSession(s) == "OOP1")!;
        await browser.SendActionAsync(grant, CdpMethods.DomFocus, new JsonObject { ["backendNodeId"] = Id("oop-in") }, frameSession, Ct); // its OOPIF: covered

        // Another tab of the same browser is not covered by this page's grant (nothing is sent there).
        var second = _web.AddBackgroundTab();
        var secondSession = await browser.SessionAsync(second.TargetId, Ct);
        var sent = _web.Browser.Requests.Count();
        await Assert.ThrowsAsync<CdpForbiddenException>(() =>
            browser.SendActionAsync(grant, CdpMethods.DomFocus, new JsonObject { ["backendNodeId"] = 1 }, secondSession, Ct));
        await Assert.ThrowsAsync<CdpForbiddenException>(() =>
            browser.PostActionAsync(grant, CdpMethods.InputDispatchKeyEvent, new JsonObject { ["type"] = "keyUp", ["key"] = "a" }, secondSession));
        Assert.Equal(sent, _web.Browser.Requests.Count());
        grant.Dispose();
        await Assert.ThrowsAsync<CdpForbiddenException>(() => browser.SendActionAsync(grant, CdpMethods.DomFocus, new JsonObject { ["backendNodeId"] = Id("name") }, session, Ct));
        await Assert.ThrowsAsync<CdpForbiddenException>(() => browser.SendAsync(CdpMethods.DomFocus, new JsonObject { ["backendNodeId"] = Id("name") }, session, Ct)); // read path
    }
}
