using Uix.Client;
using Uix.Core.Drivers;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests.Desktop;

/// <summary>Comparisons of <c>web::</c> with <c>cdp::</c> and UIA in the same private Chromium (AK-W1…W3).</summary>
internal static class WebComparisons
{
    /// <summary>The CDP selector corpus of <c>CdpDesktopTests</c> (S15) with <c>{t}</c> for the tech.</summary>
    public static readonly string[] Corpus =
    [
        " >> {t}::button[attr.data-testid=\"save\"]",
        " >> {t}::button[attr.DATA-TESTID=\"save\"]",
        " > {t}::html",
        " > {t}::body",
        " >> {t}::input[attr.type=\"checkbox\", attr.disabled]",
        " >> {t}::input[attr.type=\"checkbox\"]",
        " >> {t}::button[attr.id=\"open-inner\"]",
        " >> {t}::button[attr.data-testid=\"closed-inner\"]",
        " >> {t}::shadow-root",
        " >> {t}::my-widget >> button",
        " >> {t}::button[attr.id=\"frame-btn\"]",
        " >> {t}::button[attr.id=\"oop-btn\"]",
        " >> {t}::iframe[attr.id=\"oop-frame\"] >> a",
        " >> {t}::button[name=\"Speichern\"]",
        " >> {t}::*[axrole=\"checkbox\"]",
        " >> {t}::button[text=\"Abbrechen\"]",
        " >> {t}::button[attr.id=\"dup\"]",
        " >> {t}::section >> button[text=\"Übernehmen\"]:nth(1)",
        " >> {t}::input:right-of(label[attr.for=\"email\"])",
        " >> {t}::input:right-of(label[attr.for=\"email\"]):nth(1)",
        " >> {t}::*[frame$=\"/oopif.html\", attr.id]",
        " >> {t}::head",
    ];

    /// <summary>Elements compared with UIA (Chromium's AutomationId is the HTML id; iframes themselves differ by design, see AK-C2).</summary>
    public static readonly string[] UiaIds =
    [
        "title", "email", "agree", "news", "cancel", "impressum", "open-inner", "closed-input", "frame-btn", "frame-input", "oop-btn", "oop-link", "scroller",
    ];

    public static bool Close(NodeBounds? a, NodeBounds? b, int tolerance = 2) =>
        a is { } x && b is { } y && Math.Abs(x.X - y.X) <= tolerance && Math.Abs(x.Y - y.Y) <= tolerance &&
        Math.Abs(x.Right - y.Right) <= tolerance && Math.Abs(x.Bottom - y.Bottom) <= tolerance;

    public static bool Close(Rect? a, NodeBounds? b) => a is not null && Close(new NodeBounds(a.X, a.Y, a.Width, a.Height), b);

    /// <summary>AK-W2: web rectangles against UIA and CDP rectangles of the same elements, ≤ 2 px per edge.</summary>
    public static async Task AssertRectanglesAsync(ExtensionFixture fixture, CancellationToken cancellationToken, double expectedDevicePixelRatio)
    {
        fixture.RequireBrowser();
        var save = (WebNode)Assert.Single(await fixture.MatchAsync(" >> web::button[attr.data-testid=\"save\"]", cancellationToken));
        var (snapshot, _) = await fixture.Web.ResolveAsync(save.Handle, TimeSpan.Zero, cancellationToken);
        Assert.Equal(expectedDevicePixelRatio, snapshot.Metrics!.DevicePixelRatio, 3);
        var failures = new List<string>();
        var comparedUia = new List<string>();
        foreach (var id in UiaIds)
        {
            var web = await fixture.MatchAsync($" >> web::*[attr.id=\"{id}\"]", cancellationToken);
            var uia = await fixture.MatchAsync($" >> *[aid=\"{id}\"]", cancellationToken);
            if (web.Count != 1 || uia.Count != 1 || web[0].IsOffscreen || uia[0].IsOffscreen)
            {
                continue;
            }

            comparedUia.Add(id);
            if (!Close(web[0].Bounds, uia[0].Bounds))
            {
                failures.Add($"{id}: web {web[0].Bounds} uia {uia[0].Bounds}");
            }
        }

        var cdpAll = await fixture.MatchAsync(" >> cdp::*", cancellationToken);
        var webAll = await fixture.MatchAsync(" >> web::*", cancellationToken);
        var comparedCdp = 0;
        foreach (var cdp in cdpAll.Where(n => !n.IsOffscreen && n.Bounds is { Width: > 0, Height: > 0 } && n.GetAttribute("attr.id") is { Length: > 0 }))
        {
            var id = cdp.GetAttribute("attr.id");
            var frame = cdp.GetAttribute("frame");
            var web = webAll.Where(w => w.Role == cdp.Role && w.GetAttribute("attr.id") == id && w.GetAttribute("frame") == frame).ToArray();
            if (web.Length == 0)
            {
                failures.Add($"{cdp.Role}#{id}: no web element");
                continue;
            }

            comparedCdp++;
            if (!web.Any(w => Close(w.Bounds, cdp.Bounds)))
            {
                failures.Add($"{cdp.Role}#{id}: web {string.Join("/", web.Select(w => w.Bounds))} cdp {cdp.Bounds}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(comparedUia.Count >= 8, $"only {comparedUia.Count} elements compared with UIA: {string.Join(", ", comparedUia)}");
        Assert.Contains("open-inner", comparedUia);
        Assert.Contains("frame-btn", comparedUia);
        Assert.Contains("oop-btn", comparedUia);
        Assert.True(comparedCdp >= 15, $"only {comparedCdp} elements compared with CDP");
    }
}

/// <summary>S28 E2E at scale 1.0, zoom 100 % (AK-W1…W3 plus the router).</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebDesktopTests(ExtensionAppFixture fixture) : IClassFixture<ExtensionAppFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Corpus_selectors_find_the_same_elements_as_cdp()
    {
        fixture.RequireBrowser();
        var failures = new List<string>();
        foreach (var template in WebComparisons.Corpus)
        {
            var cdp = await fixture.MatchAsync(template.Replace("{t}", "cdp", StringComparison.Ordinal), Ct);
            var web = await fixture.MatchAsync(template.Replace("{t}", "web", StringComparison.Ordinal), Ct);
            if (cdp.Count != web.Count)
            {
                failures.Add($"{template}: cdp {cdp.Count}, web {web.Count}");
                continue;
            }

            for (var i = 0; i < cdp.Count; i++)
            {
                if (cdp[i].Role != web[i].Role || cdp[i].GetAttribute("attr.id") != web[i].GetAttribute("attr.id") ||
                    (!cdp[i].IsOffscreen && !WebComparisons.Close(cdp[i].Bounds, web[i].Bounds)))
                {
                    failures.Add($"{template} [{i}]: cdp {cdp[i].Role}#{cdp[i].GetAttribute("attr.id")} {cdp[i].Bounds}, web {web[i].Role}#{web[i].GetAttribute("attr.id")} {web[i].Bounds}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Names_match_the_cdp_accessibility_names_for_at_least_95_percent()
    {
        fixture.RequireBrowser();
        var cdpAll = await fixture.MatchAsync(" >> cdp::*[name]", Ct); // loads the AX names
        var webAll = await fixture.MatchAsync(" >> web::*", Ct);
        var named = 0;
        var same = 0;
        var differences = new List<string>();
        foreach (var cdp in cdpAll.Where(n => !string.IsNullOrEmpty(n.GetAttribute("name")) && n.Bounds is { Width: > 0, Height: > 0 } && n.Role != "document"))
        {
            var web = webAll.FirstOrDefault(w => w.Role == cdp.Role && w.GetAttribute("frame") == cdp.GetAttribute("frame") && WebComparisons.Close(w.Bounds, cdp.Bounds, 0));
            if (web is null)
            {
                continue;
            }

            named++;
            if (web.GetAttribute("name") == cdp.GetAttribute("name"))
            {
                same++;
            }
            else
            {
                differences.Add($"{cdp.Role}#{cdp.GetAttribute("attr.id")}: cdp '{cdp.GetAttribute("name")}', web '{web.GetAttribute("name")}'");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"names: {same}/{named} equal{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
        Assert.True(named >= 15, $"only {named} named elements compared");
        Assert.True(same >= Math.Ceiling(named * 0.95), $"{same}/{named} names equal:{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
    }

    [Fact]
    public Task Rectangles_match_uia_and_cdp_within_two_pixels() => WebComparisons.AssertRectanglesAsync(fixture, Ct, 1.0);

    [Fact]
    public async Task The_generator_finds_every_element_with_an_id_or_test_id_uniquely()
    {
        fixture.RequireBrowser();
        await using var client = await fixture.ConnectAsync(Ct);
        var targets = (await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> web::*[attr.id]", MaxResults = 500 }, Ct)).Matches
            .Concat((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> web::*[attr.data-testid]", MaxResults = 500 }, Ct)).Matches)
            .DistinctBy(m => m.ElementId)
            .ToArray();
        Assert.True(targets.Length >= 25, $"only {targets.Length} elements with id or data-testid");
        Assert.Contains(targets, t => t.AutomationId == "open-inner");
        Assert.Contains(targets, t => t.AutomationId == "closed-input");
        Assert.Contains(targets, t => t.AutomationId == "frame-btn");
        Assert.Contains(targets, t => t.AutomationId == "oop-btn");
        var failures = new List<string>();
        foreach (var target in targets)
        {
            var generated = await client.SelectorGenerateAsync(target.ElementId, Ct);
            var found = await client.SelectorValidateAsync(new SelectorValidateParams { Text = generated.Text }, Ct);
            if (!generated.Unique || found.Count != 1 || found.Matches[0].ElementId != target.ElementId || !generated.Text.Contains("web::", StringComparison.Ordinal))
            {
                failures.Add($"{target.Role}#{target.AutomationId}: {generated.Text} → {found.Count}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task The_router_stitches_the_tab_below_the_browser_window_and_reports_the_driver()
    {
        fixture.RequireBrowser();
        await using var client = await fixture.ConnectAsync(Ct);
        var web = Assert.Single(client.Server.DriverStatus!, d => d.Tech == "web");
        Assert.Equal(DriverState.Ready, web.State);
        Assert.Contains("chromium", web.Detail, StringComparison.Ordinal);

        var window = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window }, Ct)).Matches);
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId }, Ct);
        var document = Assert.Single(children.Nodes, c => c.Tech == "web");
        Assert.Equal(("document", "Uix Web TestApp"), (document.Role, document.Name));
        var html = Assert.Single((await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = document.ElementId }, Ct)).Nodes);
        Assert.Equal(("html", "web", "dom"), (html.Role, html.Tech, html.FrameworkId));

        var save = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> web::button[attr.data-testid=\"save\"]" }, Ct)).Matches);
        var path = await client.TreeAncestorsAsync(save.ElementId, cancellationToken: Ct);
        var host = Assert.Single(path.Nodes, a => a.ElementId == window.ElementId);
        Assert.Equal(["web"], host.AlternateTechs); // tree answers name the drivers that claim a host window
        Assert.Equal(["web:document", "web:html", "web:body"], path.Nodes.SkipWhile(a => a.ElementId != window.ElementId).Skip(1).Take(3).Select(a => $"{a.Tech}:{a.Role}"));
        var properties = await client.ElementPropertiesAsync(save.ElementId, Ct);
        Assert.Contains(properties.Properties, p => p.Name == "attr.data-testid" && p.Value == "save");
    }

    [Fact]
    public async Task The_extension_hit_test_finds_elements_in_the_page_its_frames_and_shadow_roots()
    {
        fixture.RequireBrowser();
        var session = Assert.Single(fixture.Web.Sessions);
        foreach (var selector in new[] { " >> web::button[attr.data-testid=\"save\"]", " >> web::button[attr.id=\"open-inner\"]", " >> web::button[attr.data-testid=\"closed-inner\"]", " >> web::button[attr.id=\"frame-btn\"]", " >> web::button[attr.id=\"oop-btn\"]" })
        {
            var target = (WebNode)Assert.Single(await fixture.MatchAsync(selector, Ct));
            var (snapshot, _) = await fixture.Web.ResolveAsync(target.Handle, TimeSpan.Zero, Ct);
            var b = target.Bounds!.Value;
            var (x, y) = Uix.Driver.Cdp.CdpGeometry.ToCss(b.X + (b.Width / 2), b.Y + (b.Height / 2), snapshot.Metrics!, snapshot.Page.Widget!.Viewport.X, snapshot.Page.Widget.Viewport.Y);
            var hit = await session.HitTestAsync(target.Page!.TabId, x, y, Ct);
            var element = snapshot.Find(hit.FrameId, hit.Index);
            while (element is { IsControl: false, Parent: not null })
            {
                element = element.Parent;
            }

            Assert.True(element is not null && element.FrameId == target.Dom!.FrameId && element.Index == target.Dom.Index, $"{selector}: hit {hit.FrameId}/{hit.Index} ({element})");
        }
    }

    [Fact]
    public async Task Strict_hit_tests_with_tech_web_return_the_web_element()
    {
        fixture.RequireBrowser();
        await using var client = await fixture.ConnectAsync(Ct);
        foreach (var selector in new[] { " >> web::button[attr.data-testid=\"save\"]", " >> web::button[attr.id=\"open-inner\"]", " >> web::button[attr.id=\"frame-btn\"]", " >> web::button[attr.id=\"oop-btn\"]" })
        {
            var target = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + selector }, Ct)).Matches);
            var r = target.Rect!;
            var (x, y) = (r.X + (r.Width / 2), r.Y + (r.Height / 2));
            if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != fixture.Browser!.ProcessId)
            {
                Assert.Skip("Another window covers the test browser (the extension's own hit test is covered by the test above).");
            }

            var hit = await client.ElementFromPointAsync(x, y, "web", Ct);
            Assert.Equal((target.Tech, target.ElementId), (hit.Node.Tech, hit.Node.ElementId));
        }
    }

    [Fact]
    public async Task Secret_fields_are_marked_and_their_value_is_never_read()
    {
        fixture.RequireBrowser();
        await using var client = await fixture.ConnectAsync(Ct);
        var email = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> web::input[attr.id=\"email\"]" }, Ct)).Matches);
        var properties = await client.ElementPropertiesAsync(email.ElementId, Ct);
        Assert.DoesNotContain(properties.Properties, p => p.Name.Equals("value", StringComparison.OrdinalIgnoreCase) || p.Name == "attr.value");
    }
}

/// <summary>AK-W2 at Chromium scale 1.5.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebScaledDesktopTests(ExtensionScaledFixture fixture) : IClassFixture<ExtensionScaledFixture>
{
    [Fact]
    public Task Rectangles_match_uia_and_cdp_within_two_pixels_at_scale_150() => WebComparisons.AssertRectanglesAsync(fixture, TestContext.Current.CancellationToken, 1.5);
}

/// <summary>AK-W2 at browser zoom 125 %.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebZoomedDesktopTests(ExtensionZoomedFixture fixture) : IClassFixture<ExtensionZoomedFixture>
{
    [Fact]
    public Task Rectangles_match_uia_and_cdp_within_two_pixels_at_zoom_125() => WebComparisons.AssertRectanglesAsync(fixture, TestContext.Current.CancellationToken, 1.25);
}

/// <summary>
/// AK-W4 in one browser of its own, in a fixed order (each step leaves the browser as the next one needs it): navigation → stale,
/// hung tab → timeout for that tab only, service worker stopped → reconnect after the next tab event, daemon restart → the host
/// reconnects, browser closed → stale and unavailable.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebLifecycleDesktopTests(ExtensionLifecycleFixture fixture) : IClassFixture<ExtensionLifecycleFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Navigation_hang_service_worker_stop_restart_and_browser_end()
    {
        fixture.RequireBrowser();
        await using (var client = await fixture.ConnectAsync(Ct))
        {
            // Navigation → elements of the old document are stale; the tab's entry root survives.
            var save = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> web::button[attr.data-testid=\"save\"]" }, Ct)).Matches);
            await fixture.NavigateAsync(fixture.Server.Url("second.html"));
            Assert.True(await ExtensionFixture.WaitAsync(async () => (await fixture.MatchAsync(" >> web::html", Ct)).Count == 0 || (await fixture.MatchAsync(" >> web::*[attr.data-testid=\"save\"]", Ct)).Count == 0, TimeSpan.FromSeconds(10)));
            var stale = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(save.ElementId, Ct));
            Assert.Equal(UixErrorCodes.ElementStale, stale.Code);
            await fixture.NavigateAsync(fixture.Server.Url("index.html"));
            Assert.True(await ExtensionFixture.WaitAsync(async () => (await fixture.MatchAsync(" >> web::button[attr.id=\"oop-btn\"]", Ct)).Count == 1, TimeSpan.FromSeconds(15)));
        }

        // A hung renderer (other site, own process, background tab): a timeout for that tab only, the test page still answers.
        var testTab = (string)(await fixture.TargetsAsync()).First(t => (string?)t!["type"] == "page")!["id"]!;
        var hungTab = await fixture.NewTabAsync(fixture.Server.ThirdOrigin + "/second.html");
        await fixture.ActivateAsync(testTab);
        Assert.True(await ExtensionFixture.WaitAsync(async () => (await fixture.TargetsAsync()).Any(t => (string?)t!["id"] == hungTab && ((string?)t["url"])!.EndsWith("/second.html", StringComparison.Ordinal)), TimeSpan.FromSeconds(10)));
        await Task.Delay(500, Ct); // let the page finish loading before its renderer is blocked
        var hungUrl = (string)(await fixture.TargetsAsync()).First(t => (string?)t!["id"] == hungTab)!["webSocketDebuggerUrl"]!;
        await ExtensionFixture.SendAsync(hungUrl, "Runtime.evaluate", new System.Text.Json.Nodes.JsonObject { ["expression"] = "for(;;){}" }, wait: false);
        var session = Assert.Single(fixture.Web.Sessions);
        var hungPage = (await session.PagesAsync(Ct)).Single(p => p.Url.Contains("[::1]", StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<TimeoutException>(() => fixture.Web.GetChildrenAsync(WebHandle.EntryRoot(hungPage), raw: false, Ct));
        Assert.True(await ExtensionFixture.WaitAsync(async () => (await fixture.MatchAsync(" >> web::button[attr.data-testid=\"save\"]", Ct)).Count == 1, TimeSpan.FromSeconds(10)));
        await fixture.CloseTargetAsync(hungTab);

        // Service worker stopped → the host ends; the next tab event wakes the worker, which reconnects (≤ 5 s).
        var connections = fixture.Bridge!.Connections;
        var worker = (await fixture.TargetsAsync()).First(t => (string?)t!["type"] == "service_worker" && ((string?)t["url"])!.Contains(Uix.Protocol.Bridge.BridgeInfo.TestExtensionId, StringComparison.Ordinal))!;
        await fixture.CloseTargetAsync((string)worker["id"]!);
        Assert.True(await ExtensionFixture.WaitAsync(() => Task.FromResult(fixture.Web.Sessions.Count == 0), TimeSpan.FromSeconds(5)), "the session did not end with the service worker");
        await fixture.NavigateAsync(fixture.Server.Url("index.html"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await ExtensionFixture.WaitAsync(() => Task.FromResult(fixture.Web.Sessions.Count == 1), TimeSpan.FromSeconds(5)), "no reconnect within 5 s after a tab event");
        TestContext.Current.TestOutputHelper?.WriteLine($"service worker reconnect after {watch.ElapsedMilliseconds} ms");
        Assert.True(fixture.Bridge.Connections > connections);

        // Daemon restart: a new bridge server on the same pipe; the host finds it again (discovery every 2 s) and repeats both hellos.
        var restarted = await fixture.RestartWebDriverAsync();
        Assert.True(await ExtensionFixture.WaitAsync(() => Task.FromResult(restarted.Sessions.Count == 1), TimeSpan.FromSeconds(10)),
            $"the host did not reconnect to the restarted daemon; running hosts {fixture.Bridge.RunningHosts}; host log:{Environment.NewLine}{ReadLog(fixture.HostLog)}");
        Assert.True(await ExtensionFixture.WaitAsync(async () => (await fixture.MatchAsync(" >> web::button[attr.data-testid=\"save\"]", Ct)).Count == 1, TimeSpan.FromSeconds(10)));

        // Browser closed → stale elements and an unavailable driver.
        var element = Assert.Single(await fixture.MatchAsync(" >> web::button[attr.data-testid=\"save\"]", Ct));
        fixture.Browser!.Kill();
        Assert.True(await ExtensionFixture.WaitAsync(() => Task.FromResult(!restarted.Availability.IsReady), TimeSpan.FromSeconds(10)), "the driver stayed ready after the browser ended");
        await Assert.ThrowsAsync<ElementStaleException>(() => restarted.DescribeAsync(((WebNode)element).Handle, Ct));
    }

    private static string ReadLog(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd();
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
    }
}
