using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Driver.Cdp.Tests.Fakes;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// The CDP driver against a scripted DevTools endpoint (<see cref="FakeCdpBrowser"/>): tree and views, shadow DOM, frames and
/// out-of-process iframes, rectangles, on-demand accessibility, failures, the allowlist on the wire and the cross-tech generator.
/// Deterministic, no browser needed.
/// </summary>
public sealed class CdpDriverProtocolTests : IAsyncDisposable
{
    private readonly FakeWeb _web = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _web.Driver.DisposeAsync();

    private async Task<MatchResult> MatchAsync(string selector, MatchOptions? options = null)
    {
        var parsed = SelectorEngine.Analyze(selector, _web.Drivers);
        Assert.True(parsed.Ast is not null, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain(parsed.Diagnostics, d => d.IsError);
        return await SelectorMatcher.MatchAsync(parsed.Ast!, _web.Drivers, options, Ct);
    }

    private async Task<CdpNode> SingleAsync(string selector) => (CdpNode)Assert.Single((await MatchAsync(selector)).Matches);

    private const string Window = "window[process=\"msedge.exe\"]";

    [Fact]
    public async Task Pages_attach_to_the_outermost_browser_window_as_entry_roots()
    {
        var roots = await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct);
        var root = (CdpNode)Assert.Single(roots.Candidates);
        Assert.Equal(("document", FakeWeb.Window, "Fake Page"), (root.Role, root.NativeWindow, root.GetAttribute("name")));
        Assert.Equal("http://localhost/index.html", root.GetAttribute("frame"));
        Assert.Equal(new NodeBounds(100, 200, 1600, 1200), root.Bounds);
        Assert.True(await _web.Driver.ClaimsAsync(FakeWeb.Window, FakeWeb.ProcessId, "Chrome_WidgetWin_1", Ct));
        Assert.False(await _web.Driver.ClaimsAsync(0x900, 5, "Notepad", Ct));
        Assert.Empty((await _web.Driver.AttachAsync(_web.Desktop.Children[0], Combinator.Descendant, Ct)).Candidates); // other window
    }

    [Fact]
    public async Task Snapshots_contain_open_and_closed_shadow_content()
    {
        // S29b regression: shadow roots have no DOMSnapshot box (offscreen by rectangle); the walk and the compaction dropped them
        // with all their content. They take their host's state now.
        var root = (CdpNode)Assert.Single((await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct)).Candidates);
        var subtree = await _web.Driver.GetSnapshotAsync(root.Handle, includeOffscreen: false, Ct);
        var all = subtree.Root.SelfAndDescendants().ToList();
        var roots = all.Where(e => e.Role == "shadow-root").ToList();
        Assert.Equal(2, roots.Count); // open and closed; user-agent shadow DOM stays out
        Assert.All(roots, r => Assert.False(r.States.HasFlag(Uix.Core.Snapshots.SnapshotStates.Offscreen)));
        Assert.Contains(all, e => e is { Role: "button", Name: "Offen", IsInteractive: true });
        Assert.Contains(all, e => e is { Role: "button", Name: "Zu", IsInteractive: true });
    }

    [Fact]
    public async Task Control_view_leaves_out_head_script_text_comments_and_user_agent_shadow_roots()
    {
        var root = (CdpNode)Assert.Single((await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct)).Candidates);
        Assert.Equal(["html"], (await _web.Driver.GetChildrenAsync(root.Handle, raw: false, Ct)).Select(n => n.Role));
        Assert.Equal(["#doctype", "html"], (await _web.Driver.GetChildrenAsync(root.Handle, raw: true, Ct)).Select(n => n.Role));

        var html = (await _web.Driver.GetChildrenAsync(root.Handle, raw: false, Ct))[0];
        Assert.Equal(["body"], (await _web.Driver.GetChildrenAsync(html.Handle, raw: false, Ct)).Select(n => n.Role));
        Assert.Equal(["head", "body"], (await _web.Driver.GetChildrenAsync(html.Handle, raw: true, Ct)).Select(n => n.Role));

        var email = await SingleAsync(Window + " >> cdp::input[attr.id=\"email\"]");
        Assert.Empty(await _web.Driver.GetChildrenAsync(email.Handle, raw: true, Ct)); // user-agent shadow DOM is not shown
        Assert.Empty((await MatchAsync(Window + " >> cdp::script")).Matches);
    }

    [Fact]
    public async Task Descendants_cross_shadow_roots_and_frames_in_document_order()
    {
        var buttons = (await MatchAsync(Window + " >> cdp::button")).Matches.Cast<CdpNode>().ToArray();
        Assert.Equal(["save", "cancel", "open-inner", "closed-inner", "frame-btn", "oop-btn", "scroll-btn", "hidden-btn"],
            buttons.Select(b => b.GetAttribute("attr.id") ?? b.GetAttribute("attr.data-testid")));
        Assert.Equal("http://127.0.0.1/oopif.html", buttons[5].GetAttribute("frame"));
        Assert.Equal("http://localhost/frame.html", buttons[4].GetAttribute("frame"));

        Assert.Equal(2, (await MatchAsync(Window + " >> cdp::shadow-root")).Matches.Count);
        Assert.Single((await MatchAsync(Window + " >> cdp::div[attr.id=\"closed\"] > shadow-root > button")).Matches);
        Assert.Single((await MatchAsync(Window + " >> cdp::iframe[attr.id=\"oop\"] > document >> button")).Matches);
        Assert.Single((await MatchAsync(Window + " > cdp::html")).Matches);
        Assert.Empty((await MatchAsync(Window + " > cdp::body")).Matches);
    }

    [Fact]
    public async Task Descendant_results_report_their_nesting()
    {
        var context = (CdpNode)Assert.Single((await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct)).Candidates);
        var segment = SelectorParser.Parse("cdp::*").Ast!.Steps[0].Segment;
        var found = await _web.Driver.FindAsync(context, segment, Combinator.Descendant, Ct);
        Assert.Equal(found.Candidates.Count, found.Containers!.Count);
        var nodes = found.Candidates.Cast<CdpNode>().ToList();
        var openInner = nodes.FindIndex(n => n.GetAttribute("attr.id") == "open-inner");
        Assert.Equal("shadow-root", nodes[found.Containers[openInner]].Role);
        Assert.Equal(-1, found.Containers[0]); // html
    }

    [Fact]
    public async Task Attributes_are_case_insensitive_and_absent_differs_from_empty()
    {
        Assert.Single((await MatchAsync(Window + " >> cdp::input[attr.ID=\"email\"]")).Matches);
        var agree = await SingleAsync(Window + " >> cdp::input[attr.disabled]");
        Assert.Equal(("agree", ""), (agree.GetAttribute("attr.id"), agree.GetAttribute("attr.disabled")));
        Assert.Null((await SingleAsync(Window + " >> cdp::input[attr.id=\"email\"]")).GetAttribute("attr.disabled"));
        Assert.Equal(2, (await MatchAsync(Window + " >> cdp::input[attr.disabled=\"\"]")).Matches.Count); // missing counts as empty
        Assert.Equal("Speichern", (await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]")).GetAttribute("text"));
    }

    [Fact]
    public async Task Namespaced_keys_list_addressable_attributes_without_style()
    {
        var email = await SingleAsync(Window + " >> cdp::input[attr.id=\"email\"]");
        Assert.Equal(["attr.id", "attr.type"], email.NamespacedKeys);
    }

    [Fact]
    public async Task Rectangles_follow_device_pixels_scroll_and_frame_offsets()
    {
        Assert.Equal(new NodeBounds(120, 260, 120, 40), (await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]")).Bounds);
        Assert.Equal(new NodeBounds(206, 448, 80, 40), (await SingleAsync(Window + " >> cdp::button[attr.id=\"frame-btn\"]")).Bounds);
        Assert.Equal(new NodeBounds(710, 450, 100, 40), (await SingleAsync(Window + " >> cdp::button[attr.id=\"oop-btn\"]")).Bounds);

        var scrolled = await SingleAsync(Window + " >> cdp::button[attr.id=\"scroll-btn\"]");
        Assert.Equal((new NodeBounds(120, 860, 100, 40), true), (scrolled.Bounds, scrolled.IsOffscreen)); // clipped by its scroll container
        var hidden = await SingleAsync(Window + " >> cdp::button[attr.id=\"hidden-btn\"]");
        Assert.Equal((null, true), (hidden.Bounds, hidden.IsOffscreen));
        Assert.False((await SingleAsync(Window + " >> cdp::button[attr.id=\"cancel\"]")).IsOffscreen);
    }

    [Fact]
    public async Task Visual_viewport_offset_and_scale_move_the_rectangles()
    {
        _web.Page.ViewportOffsetX = 5;
        _web.Page.ViewportOffsetY = 10;
        _web.Page.ViewportScale = 1.5;
        var save = await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]");
        Assert.Equal(new NodeBounds(100 + 15, 200 + 60, 180, 60), save.Bounds); // (10-5)·2·1.5, (30-10)·2·1.5
    }

    [Fact]
    public async Task Accessible_name_is_read_only_when_a_filter_or_the_generator_needs_it()
    {
        await MatchAsync(Window + " >> cdp::button");
        Assert.DoesNotContain(CdpMethods.AccessibilityGetPartialAXTree, _web.Browser.Methods);

        var cancel = await SingleAsync(Window + " >> cdp::button[name=\"Abbrechen\"]");
        Assert.Equal("button", cancel.GetAttribute("axrole"));
        Assert.Equal(8, _web.Browser.Methods.Count(m => m == CdpMethods.AccessibilityGetPartialAXTree)); // one per button candidate
        Assert.Single((await MatchAsync(Window + " >> cdp::*[axrole=\"checkbox\"]")).Matches);
    }

    [Fact]
    public async Task Background_tab_is_an_offscreen_entry_root_without_rectangles()
    {
        _web.AddBackgroundTab();
        var roots = (await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct)).Candidates.Cast<CdpNode>().ToArray();
        Assert.Equal(["Fake Page", "Second"], roots.Select(r => r.GetAttribute("name")));
        Assert.Equal((false, true), (roots[0].IsOffscreen, roots[1].IsOffscreen));
        Assert.Null(roots[1].Bounds);
        var second = await SingleAsync(Window + " >> cdp::button[attr.id=\"second-btn\"]");
        Assert.Equal((null, true), (second.Bounds, second.IsOffscreen));
    }

    [Fact]
    public async Task First_segment_with_prefix_starts_at_the_driver_root()
    {
        Assert.Single((await MatchAsync("cdp::document")).Matches); // the entry roots themselves
        Assert.Single((await MatchAsync(">> cdp::button[attr.id=\"oop-btn\"]")).Matches); // all their descendants
        Assert.Empty((await MatchAsync(">> cdp::document[frame$=\"index.html\"]")).Matches); // entry roots are no descendants
    }

    [Fact]
    public async Task Path_runs_from_the_driver_root_through_shadow_roots_and_frames()
    {
        var inner = await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"closed-inner\"]");
        Assert.Equal(["#root", "document", "html", "body", "div", "shadow-root", "button"], (await _web.Driver.GetPathAsync(inner, Ct)).Select(n => n.Role));
        var oop = await SingleAsync(Window + " >> cdp::button[attr.id=\"oop-btn\"]");
        Assert.Equal(["#root", "document", "html", "body", "iframe", "document", "html", "body", "button"], (await _web.Driver.GetPathAsync(oop, Ct)).Select(n => n.Role));
    }

    [Fact]
    public async Task Generator_is_unique_for_every_element_with_testid_or_id()
    {
        var targets = (await MatchAsync(Window + " >> cdp::*[attr.id]")).Matches
            .Concat((await MatchAsync(Window + " >> cdp::*[attr.data-testid]")).Matches)
            .DistinctBy(n => n.Identity)
            .ToArray();
        Assert.Equal(16, targets.Length);
        foreach (var target in targets)
        {
            var generated = await SelectorGenerator.GenerateAsync(target, _web.Drivers, Ct);
            Assert.True(generated.Unique, generated.Text);
            Assert.Contains(" >> cdp::", generated.Text, StringComparison.Ordinal);
            var match = Assert.Single((await MatchAsync(generated.Text)).Matches);
            Assert.Equal(target.Identity, match.Identity);
        }

        var save = (await MatchAsync(Window + " >> cdp::button[name=\"Speichern\"]")).Matches[0];
        Assert.EndsWith("cdp::button[attr.data-testid=\"save\"]", (await SelectorGenerator.GenerateAsync(save, _web.Drivers, Ct)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hit_test_goes_through_the_out_of_process_iframe()
    {
        _web.Host.WindowAtPoint = FakeWeb.Widget;
        Assert.Equal("save", (await _web.Driver.FromPointAsync(150, 270, Ct))?.GetAttribute("attr.data-testid"));
        Assert.Equal("oop-btn", (await _web.Driver.FromPointAsync(720, 460, Ct))?.GetAttribute("attr.id"));
        _web.Host.WindowAtPoint = 0x900;
        Assert.Null(await _web.Driver.FromPointAsync(150, 270, Ct));
    }

    // S18 (CDP hit-test NFR): a stream of picker hit tests never waits for a capture – past half its age the cached snapshot
    // starts the next one in the background. Selector searches keep the plain cache (no extra captures). Ages run on a manual
    // clock; capture costs are real (Stopwatch timestamps).
    [Fact]
    public async Task Hit_tests_refresh_the_snapshot_ahead_but_selectors_do_not()
    {
        var time = new ManualClock();
        var web = new FakeWeb(time);
        await using var _ = web.Driver;
        web.Host.WindowAtPoint = FakeWeb.Widget;
        int Captures() => web.Browser.Methods.Count(m => m == CdpMethods.DomSnapshotCaptureSnapshot);

        Assert.NotNull(await web.Driver.FromPointAsync(150, 270, Ct));
        var afterFirst = Captures(); // one capture = one captureSnapshot per session (page and out-of-process iframe)
        Assert.True(afterFirst >= 1);
        time.Advance(CdpBrowser.SnapshotLifetime / 2 - TimeSpan.FromMilliseconds(10));
        Assert.NotNull(await web.Driver.FromPointAsync(150, 270, Ct)); // young snapshot: no capture, no prefetch
        await Task.Delay(100, Ct);
        Assert.Equal(afterFirst, Captures());

        time.Advance(TimeSpan.FromMilliseconds(20)); // past half the age, still valid
        Assert.Equal("save", (await web.Driver.FromPointAsync(150, 270, Ct))?.GetAttribute("attr.data-testid")); // served from the cache …
        await Uix.Tests.Shared.Wait.UntilAsync(() => Captures() == 2 * afterFirst, TimeSpan.FromSeconds(2), "… while the next capture runs in the background");
        await Task.Delay(50, Ct); // the background capture lands in the cache

        // The prefetched snapshot (taken at the clock's current time) serves the next hit test without another capture.
        time.Advance(CdpBrowser.SnapshotLifetime / 2 - TimeSpan.FromMilliseconds(10));
        Assert.NotNull(await web.Driver.FromPointAsync(150, 270, Ct));
        await Task.Delay(100, Ct);
        Assert.Equal(2 * afterFirst, Captures());

        // Selector searches: past half the age no prefetch.
        time.Advance(CdpBrowser.SnapshotLifetime * 2);
        Assert.NotEmpty((await MatchAsync(web, Window + " >> cdp::button")).Matches);
        var beforeSelectors = Captures();
        time.Advance(CdpBrowser.SnapshotLifetime / 2 + TimeSpan.FromMilliseconds(10));
        Assert.NotEmpty((await MatchAsync(web, Window + " >> cdp::button")).Matches);
        await Task.Delay(100, Ct);
        Assert.Equal(beforeSelectors, Captures());
    }

    // Review S18: when a capture takes longer than half the age limit, a prefetch would land half aged – no refresh ahead then.
    [Fact]
    public async Task Slow_captures_are_not_refreshed_ahead()
    {
        var time = new ManualClock();
        var web = new FakeWeb(time);
        await using var _ = web.Driver;
        web.Host.WindowAtPoint = FakeWeb.Widget;
        int Captures() => web.Browser.Methods.Count(m => m == CdpMethods.DomSnapshotCaptureSnapshot);
        web.Page.ResponseDelay = TimeSpan.FromMilliseconds(80); // a capture takes several round trips: well over 150 ms

        Assert.NotNull(await web.Driver.FromPointAsync(150, 270, Ct));
        var afterFirst = Captures();
        time.Advance(CdpBrowser.SnapshotLifetime / 2 + TimeSpan.FromMilliseconds(10));
        Assert.NotNull(await web.Driver.FromPointAsync(150, 270, Ct));
        await Task.Delay(600, Ct);
        Assert.Equal(afterFirst, Captures());
    }

    private static async Task<MatchResult> MatchAsync(FakeWeb web, string selector)
    {
        var parsed = SelectorEngine.Analyze(selector, web.Drivers);
        Assert.NotNull(parsed.Ast);
        return await SelectorMatcher.MatchAsync(parsed.Ast!, web.Drivers, null, Ct);
    }

    /// <summary>A clock the test moves by hand (snapshot ages); timestamps stay real.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public async Task Hung_page_is_skipped_and_known_hangs_fail_fast()
    {
        await MatchAsync(Window + " >> cdp::button"); // sessions attached
        _web.Page.Frames[0].Hung = true; // the out-of-process iframe's renderer hangs
        await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct);
        var partial = await MatchAsync(Window + " >> cdp::button");
        Assert.Equal(7, partial.Matches.Count);
        Assert.Contains(partial.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("cdp frame OOP1 (not responding)", StringComparison.Ordinal));

        _web.Page.Hung = true; // now the page itself
        await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct);
        var sw = Stopwatch.StartNew();
        var first = await MatchAsync(Window + " >> cdp::button");
        Assert.Empty(first.Matches);
        Assert.Contains(first.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("not responding", StringComparison.Ordinal));
        await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct);
        sw.Restart();
        Assert.Empty((await MatchAsync(Window + " >> cdp::button")).Matches);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(250), $"second search waited {sw.Elapsed}");
    }

    [Fact]
    public async Task Elements_of_a_closed_browser_are_stale()
    {
        var save = await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]");
        _web.Browser.Close();
        await Task.Delay(50, Ct);
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(save.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.GetChildrenAsync(save.Handle, raw: false, Ct));
    }

    [Fact]
    public async Task Removed_element_and_closed_page_are_stale()
    {
        var cancel = await SingleAsync(Window + " >> cdp::button[attr.id=\"cancel\"]");
        var body = _web.Page.Document.Children[1].Children[1];
        body.Children.RemoveAll(n => n.Attributes.Any(a => a.Value == "cancel"));
        await Task.Delay(CdpBrowser.FreshLifetime + TimeSpan.FromMilliseconds(50), Ct); // describe uses a snapshot of at most 100 ms
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(cancel.Handle, Ct));

        _web.Browser.Pages.Clear();
        await Task.Delay(CdpBrowser.PagesLifetime + TimeSpan.FromMilliseconds(50), Ct);
        var root = CdpHandle.EntryRoot(cancel.Page!);
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.GetChildrenAsync(root, raw: false, Ct));
    }

    [Fact]
    public async Task Only_allowlisted_methods_and_the_fixed_expression_reach_the_wire()
    {
        await MatchAsync(Window + " >> cdp::button[name=\"Abbrechen\"]");
        var save = await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]");
        await _web.Driver.GetPropertiesAsync(save.Handle, Ct);
        _web.Host.WindowAtPoint = FakeWeb.Widget;
        await _web.Driver.FromPointAsync(720, 460, Ct);
        await SelectorGenerator.GenerateAsync(save, _web.Drivers, Ct);

        Assert.NotEmpty(_web.Browser.Requests);
        Assert.All(_web.Browser.Methods, m => Assert.True(CdpMethods.IsAllowed(m), m));
        foreach (var evaluate in _web.Browser.Requests.Where(r => r["method"]!.GetValue<string>() == CdpMethods.RuntimeEvaluate))
        {
            Assert.Equal(CdpExpressions.ViewportMetrics, evaluate["params"]!["expression"]!.GetValue<string>());
            Assert.True(evaluate["params"]!["throwOnSideEffect"]!.GetValue<bool>());
        }

        var autoAttach = _web.Browser.Requests.First(r => r["method"]!.GetValue<string>() == CdpMethods.TargetSetAutoAttach);
        Assert.False(autoAttach["params"]!["waitForDebuggerOnStart"]!.GetValue<bool>()); // never pauses a page
    }

    [Fact]
    public async Task Properties_name_attributes_and_page_facts()
    {
        var save = await SingleAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]");
        var properties = (await _web.Driver.GetPropertiesAsync(save.Handle, Ct)).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("Speichern", properties["Name (accessible)"]);
        Assert.Equal("save", properties["attr.data-testid"]);
        Assert.Equal("120,260,120,40", properties["BoundingRectangle"]);
        Assert.Equal("2", properties["DevicePixelRatio"]);
        Assert.Equal("http://127.0.0.1:9222", properties["Endpoint"]);
    }

    [Fact]
    public void Vocabulary_accepts_custom_elements_and_attr_keys()
    {
        var analysis = SelectorEngine.Analyze(Window + " >> cdp::my-widget[attr.data-x=\"1\", text=\"a\", axrole=\"button\", frame^=\"http\"]", _web.Drivers);
        Assert.Empty(analysis.Diagnostics);
        var unknown = SelectorEngine.Analyze(Window + " >> cdp::button[aid=\"x\"]", _web.Drivers);
        Assert.Contains(unknown.Diagnostics, d => d.Code == DiagnosticCodes.UnknownKey);
        Assert.Contains(SelectorEngine.Analyze(Window + " >> cdp::blink", _web.Drivers).Diagnostics, d => d.Code == DiagnosticCodes.UnknownRole);
    }

    [Theory]
    [InlineData(":r1:", true)]
    [InlineData("«r3»", true)]
    [InlineData("ember123", true)]
    [InlineData("css-1x2y3z", true)]
    [InlineData("sc-AbCdEf", true)]
    [InlineData("Button_root__3fA9c", true)]
    [InlineData("save", false)]
    [InlineData("frame-btn", false)]
    [InlineData("open-inner", false)]
    public void Generator_avoids_volatile_framework_ids(string value, bool volatileValue) =>
        Assert.Equal(volatileValue, CdpVocabulary.IsVolatile("attr.id", value));

    [Fact]
    public void Model_request_is_built_from_the_fixed_expression()
    {
        var request = DomSnapshotBuilder.MetricsRequest();
        CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, request);
        Assert.Equal(CdpExpressions.ViewportMetrics, request["expression"]!.GetValue<string>());
        Assert.True(request["throwOnSideEffect"]!.GetValue<bool>());
        Assert.IsType<JsonObject>(request);
    }
}
