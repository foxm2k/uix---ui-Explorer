using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Driver.Web.Tests.Fakes;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// The web driver against a scripted extension (<see cref="FakeBridge"/>): sessions, tab placement, tree and views, frames and shadow
/// roots, rectangles, hit tests, stale elements, hung tabs and the generator. Deterministic, no browser.
/// </summary>
public sealed class WebDriverTests : IAsyncDisposable
{
    private const string Window = "window[process=\"msedge.exe\"]";

    private readonly FakeBrowser _web = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _web.Driver.DisposeAsync();

    private async Task<MatchResult> MatchAsync(string selector)
    {
        var parsed = SelectorEngine.Analyze(selector, _web.Drivers);
        Assert.True(parsed.Ast is not null, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        Assert.DoesNotContain(parsed.Diagnostics, d => d.IsError);
        return await SelectorMatcher.MatchAsync(parsed.Ast!, _web.Drivers, null, Ct);
    }

    private static readonly Segment Button = new("web", "button", [], null, default, default);

    private async Task<WebNode> SingleAsync(string selector) => (WebNode)Assert.Single((await MatchAsync(selector)).Matches);

    [Fact]
    public async Task Without_a_connected_browser_the_driver_is_unavailable_and_finds_nothing()
    {
        Assert.False(_web.Driver.Availability.IsReady);
        Assert.Contains("uix ext install", _web.Driver.StatusDetail);
        var unavailable = SelectorEngine.Analyze(Window + " >> web::button", _web.Drivers);
        Assert.Contains(unavailable.Diagnostics, d => d.Code == DiagnosticCodes.TechUnavailable && d.Message.Contains("uix ext install", StringComparison.Ordinal));
        Assert.False(_web.Driver.Claims(FakeBrowser.Window, FakeBrowser.ProcessId, "Chrome_WidgetWin_1"));

        var disabled = new WebDriver(new WebOptions { Enabled = false }, _web.Host);
        Assert.Contains("disabled", disabled.Availability.Reason);
        disabled.StartBridge("uix.test.never"); // no pipe, no exception
        await disabled.DisposeAsync();
    }

    [Fact]
    public async Task A_session_says_hello_claims_its_window_and_reports_the_browser()
    {
        var session = await _web.ConnectAsync();
        Assert.Equal($"{FakeBrowser.ProcessId}-{FakeBrowser.Profile}", session.Key);
        var (method, payload) = Assert.Single(_web.Bridge.Notifications);
        Assert.Equal((BridgeMethods.DaemonHello, false), (method, ((DaemonHello)payload).Actions));
        Assert.True(_web.Driver.Availability.IsReady);
        Assert.Equal("edge 139 (pid 77, extension 0.1.0)", _web.Driver.StatusDetail);
        Assert.True(_web.Driver.Claims(FakeBrowser.Window, FakeBrowser.ProcessId, "Chrome_WidgetWin_1"));
        Assert.False(_web.Driver.Claims(FakeBrowser.Window, FakeBrowser.ProcessId, "Notepad"));
        Assert.False(_web.Driver.Claims(0x900, 12, "Chrome_WidgetWin_1"));
    }

    [Fact]
    public async Task Tabs_attach_to_their_browser_window_and_only_the_active_one_has_a_viewport()
    {
        await _web.ConnectAsync();
        var roots = await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct);
        var nodes = roots.Candidates.Cast<WebNode>().ToArray();
        Assert.Equal(["Uix Web TestApp", "Other", "Example"], nodes.Select(n => n.GetAttribute("name")));
        Assert.All(nodes, n => Assert.Equal(("document", FakeBrowser.Window), (n.Role, n.NativeWindow)));
        Assert.Equal(new NodeBounds(100, 200, 1500, 1050), nodes[0].Bounds);
        Assert.False(nodes[0].IsOffscreen);
        Assert.True(nodes[1].IsOffscreen);
        Assert.Null(nodes[1].Bounds);
        Assert.Equal("http://localhost/index.html", nodes[0].GetAttribute("frame"));
        Assert.Equal(nodes.Select(n => n.Identity), (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct)).Select(n => n.Identity));
        Assert.Empty((await _web.Driver.AttachAsync(new Uix.Tests.Shared.FakeNode("window").Hwnd(0x900), Combinator.Descendant, Ct)).Candidates);
    }

    [Fact]
    public async Task Elements_in_the_page_frames_and_shadow_roots_get_physical_rectangles()
    {
        await _web.ConnectAsync();
        var save = await SingleAsync(Window + " >> web::button[attr.data-testid=\"save\"]");
        Assert.Equal(new NodeBounds(130, 350, 180, 60), save.Bounds);
        Assert.Equal(("Speichern", "button", "Speichern"), (save.GetAttribute("name"), save.GetAttribute("axrole"), save.GetAttribute("text")));

        var inner = await SingleAsync(Window + " >> web::button[name=\"Offen\"]");
        Assert.Equal(new NodeBounds(130, 440, 150, 60), inner.Bounds);
        Assert.Equal("shadow-root", inner.Dom!.Parent!.Role);

        var inFrame = await SingleAsync(Window + " >> web::iframe[attr.id=\"same\"] >> web::button[attr.id=\"frame-btn\"]");
        Assert.Equal(new NodeBounds(265, 575, 120, 60), inFrame.Bounds);
        Assert.Equal("http://127.0.0.1/frame.html", inFrame.GetAttribute("frame"));

        var below = await SingleAsync(Window + " >> web::button[attr.id=\"scroll-btn\"]");
        Assert.True(below.IsOffscreen); // clipped by the scroll container and outside the viewport
    }

    [Fact]
    public async Task Head_script_and_unlinked_frames_are_not_in_the_control_view()
    {
        await _web.ConnectAsync();
        Assert.Empty((await MatchAsync(Window + " >> web::script")).Matches);
        Assert.Empty((await MatchAsync(Window + " >> web::title")).Matches);
        var all = await MatchAsync(Window + " >> web::button");
        Assert.Equal(["save", "open-inner", "frame-btn", "scroll-btn"], all.Matches.Select(m => m.GetAttribute("attr.data-testid") ?? m.GetAttribute("attr.id")));

        var root = (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct))[0];
        var found = await _web.Driver.FindAsync(root, Button, Combinator.Descendant, Ct);
        Assert.Contains(found.Skipped, s => s.Contains("lost.html", StringComparison.Ordinal) && s.Contains("not linked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Raw_children_include_text_the_control_view_does_not()
    {
        await _web.ConnectAsync();
        var save = await SingleAsync(Window + " >> web::button[attr.data-testid=\"save\"]");
        Assert.Equal(["#text"], (await _web.Driver.GetChildrenAsync(save.Handle, raw: true, Ct)).Select(c => c.Role));
        Assert.Empty(await _web.Driver.GetChildrenAsync(save.Handle, raw: false, Ct));
        var path = await _web.Driver.GetPathAsync(save.Handle, Ct);
        Assert.Equal(["#root", "document", "html", "body", "button"], path.Select(n => n.Role));
    }

    [Fact]
    public async Task A_tab_without_site_access_is_an_entry_root_without_children_and_names_the_reason()
    {
        await _web.ConnectAsync();
        var roots = await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct);
        var example = roots.Single(r => r.GetAttribute("name") == "Example");
        Assert.Empty(await _web.Driver.GetChildrenAsync(example.Handle, raw: false, Ct));
        var found = await _web.Driver.FindAsync(example, Button, Combinator.Descendant, Ct);
        Assert.Contains(found.Skipped, s => s.Contains("no site access", StringComparison.Ordinal));
        Assert.Equal("Example", (await _web.Driver.DescribeAsync(example.Handle, Ct)).GetAttribute("name"));
    }

    [Fact]
    public async Task Properties_never_carry_a_value_of_a_secret_field()
    {
        await _web.ConnectAsync();
        var pw = await SingleAsync(Window + " >> web::input[attr.type=\"password\"]");
        var properties = await _web.Driver.GetPropertiesAsync(pw.Handle, Ct);
        Assert.Contains(properties, p => p.Name == "IsSensitive" && p.Value == "true");
        Assert.DoesNotContain(properties, p => p.Name.Contains("value", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(properties, p => p.Name == "Browser" && p.Value == "edge 139");
        Assert.Contains(properties, p => p.Name == "attr.id" && p.Value == "pw");
    }

    [Fact]
    public async Task Hit_tests_map_the_point_to_css_and_lift_text_to_its_element()
    {
        await _web.ConnectAsync();
        DomHitTestParams? asked = null;
        _web.Bridge.HitTest = p =>
        {
            asked = p;
            return new DomHitTestResult { FrameId = 0, DocumentId = "D-main", Index = 6 }; // the text node inside the button
        };
        _web.Host.WindowAtPoint = FakeBrowser.Widget;
        var hit = await _web.Driver.FromPointAsync(160, 380, Ct);
        Assert.Equal((1, 40.0, 120.0), (asked!.TabId, asked.X, asked.Y));
        Assert.Equal(("button", "save"), (hit!.Role, hit.GetAttribute("attr.data-testid")));

        _web.Bridge.HitTest = _ => new DomHitTestResult { FrameId = 4, DocumentId = "D-frame", Index = 3 };
        Assert.Equal("frame-btn", (await _web.Driver.FromPointAsync(270, 580, Ct))!.GetAttribute("attr.id"));

        _web.Bridge.HitTest = _ => new DomHitTestResult { FrameId = -1, Index = -1 };
        Assert.True((await _web.Driver.FromPointAsync(270, 580, Ct))!.IsEntryRoot);

        Assert.Null(await _web.Driver.FromPointAsync(5000, 5000, Ct)); // outside every viewport
        _web.Host.WindowAtPoint = 0x900;
        Assert.Null(await _web.Driver.FromPointAsync(160, 380, Ct)); // another window covers the browser

        // S29b review: a tab that does not answer is "unknown", not "nothing there" (the recorder's secret check fails closed on it).
        _web.Host.WindowAtPoint = FakeBrowser.Widget;
        _web.Bridge.HitTestHung = true;
        await Assert.ThrowsAnyAsync<TimeoutException>(() => _web.Driver.FromPointAsync(160, 380, Ct));
    }

    [Fact]
    public async Task Elements_go_stale_after_a_navigation_a_closed_tab_or_a_disconnect()
    {
        await _web.ConnectAsync();
        var save = await SingleAsync(Window + " >> web::button[attr.data-testid=\"save\"]");
        var root = (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct))[0];

        _web.MainDocumentId = "D-main-2"; // same tab, new document
        _web.Bridge.Snapshots[1] = () => _web.MainSnapshot(_web.MainDocumentId);
        _web.Bridge.RaiseTabsChanged(1);
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(save.Handle, Ct));
        Assert.Equal("Uix Web TestApp", (await _web.Driver.DescribeAsync(root.Handle, Ct)).GetAttribute("name")); // entry roots survive navigations

        _web.Bridge.Tabs = _web.Bridge.Tabs with { Tabs = _web.Bridge.Tabs.Tabs.Skip(1).ToArray() };
        _web.Bridge.RaiseTabsChanged(null);
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(root.Handle, Ct));

        _web.Bridge.Disconnect();
        await Task.Yield();
        Assert.False(_web.Driver.Availability.IsReady);
        var other = (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct)).Count;
        Assert.Equal(0, other);
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(save.Handle with { }, Ct));
    }

    [Fact]
    public async Task Snapshots_are_shared_and_cached_and_tabs_changed_invalidates_them()
    {
        await using var web = new FakeBrowser(new WebOptions { SnapshotLifetime = TimeSpan.FromMinutes(1), TabsLifetime = TimeSpan.FromMinutes(1) });
        await web.ConnectAsync();
        var parsed = SelectorEngine.Analyze(Window + " >> web::button", web.Drivers);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SelectorMatcher.MatchAsync(parsed.Ast!, web.Drivers, null, Ct)));
        Assert.Equal([1, 2, 3], web.Bridge.SnapshotTabs.Order());
        Assert.Equal(1, web.Bridge.Count(BridgeMethods.TabsList));

        web.Bridge.RaiseTabsChanged(1);
        await SelectorMatcher.MatchAsync(parsed.Ast!, web.Drivers, null, Ct);
        Assert.Equal([1, 1, 2, 3], web.Bridge.SnapshotTabs.Order());
        Assert.Equal(2, web.Bridge.Count(BridgeMethods.TabsList));
    }

    [Fact]
    public async Task A_hung_tab_costs_its_own_search_only()
    {
        await _web.ConnectAsync();
        _web.Bridge.Hung.Add(2);
        var found = await MatchAsync(Window + " >> web::button[attr.data-testid=\"save\"]");
        Assert.Single(found.Matches);
        var root = (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct)).Single(r => r.GetAttribute("name") == "Other");
        var result = await _web.Driver.FindAsync(root, Button, Combinator.Descendant, Ct);
        Assert.Contains(result.Skipped, s => s.Contains("not responding", StringComparison.Ordinal));

        // Hung now: further requests fail at once (SPEC-PHASE6 §6.3), without a new bridge request.
        var session = Assert.Single(_web.Driver.Sessions);
        Assert.True(session.IsHung(2));
        var snapshots = _web.Bridge.SnapshotTabs.Count(t => t == 2);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<WebPageHungException>(() => _web.Driver.GetChildrenAsync(root.Handle, raw: false, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(100), $"{watch.Elapsed}");
        Assert.Equal(snapshots, _web.Bridge.SnapshotTabs.Count(t => t == 2));

        // The tab answers again: the probe ends the state.
        _web.Bridge.Hung.Remove(2);
        var recovered = System.Diagnostics.Stopwatch.StartNew();
        while (session.IsHung(2))
        {
            Assert.True(recovered.Elapsed < TimeSpan.FromSeconds(3), "the probe did not notice the recovery");
            await Task.Delay(20, Ct);
        }

        Assert.NotNull(await _web.Driver.GetChildrenAsync(root.Handle, raw: false, Ct));
    }

    [Fact]
    public async Task Bridge_errors_other_than_a_closed_tab_are_named_as_skipped_not_swallowed()
    {
        await _web.ConnectAsync();
        _web.Bridge.Snapshots[2] = () => throw new BridgeException(BridgeErrorCodes.TooLarge, "The result exceeds 32 MB.");
        var root = (await _web.Driver.GetEntryRootsAsync(FakeBrowser.Window, Ct)).Single(r => r.GetAttribute("name") == "Other");
        var result = await _web.Driver.FindAsync(root, Button, Combinator.Descendant, Ct);
        Assert.Contains(result.Skipped, s => s.Contains("32 MB", StringComparison.Ordinal));
        await Assert.ThrowsAsync<ElementAccessDeniedException>(() => _web.Driver.GetChildrenAsync(root.Handle, raw: false, Ct));
    }

    [Fact]
    public async Task The_generator_builds_a_unique_cross_tech_selector()
    {
        await _web.ConnectAsync();
        var save = await SingleAsync(Window + " >> web::button[attr.data-testid=\"save\"]");
        var generated = await SelectorGenerator.GenerateAsync(save, _web.Drivers, Ct);
        Assert.True(generated.Unique, generated.Text);
        Assert.Contains("web::", generated.Text, StringComparison.Ordinal);
        Assert.Single((await MatchAsync(generated.Text)).Matches);

        var inFrame = await SingleAsync(Window + " >> web::button[attr.id=\"frame-btn\"]");
        var frameSelector = await SelectorGenerator.GenerateAsync(inFrame, _web.Drivers, Ct);
        Assert.True(frameSelector.Unique, frameSelector.Text);
        Assert.Equal(inFrame.Identity, Assert.Single((await MatchAsync(frameSelector.Text)).Matches).Identity);
    }

    [Fact]
    public async Task A_new_connection_of_the_same_profile_replaces_the_old_one()
    {
        var first = await _web.ConnectAsync();
        var second = new FakeBridge { Tabs = _web.Bridge.Tabs };
        var replaced = await _web.Driver.AddSessionAsync(second, FakeBrowser.HostHello, FakeBrowser.ExtHello);
        Assert.True(first.IsClosed);
        Assert.Same(replaced, Assert.Single(_web.Driver.Sessions));
        Assert.True(_web.Bridge.Completion.IsCompleted);
    }
}
