using Uix.Client;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// S14 router (SPEC-PHASE3 §3, ARCHITECTURE §6.3) against fake trees: <see cref="FakeTree.WithForeign"/> with a UIA-like host and a
/// web-like foreign driver. Windows: 0x100 = ForeignWindow, 0x101 = ForeignHost (render widget), 0x102 = SecondHost.
/// </summary>
public sealed class MultiTechRoutingTests : IAsyncDisposable
{
    private readonly FakeNode _desktop;
    private readonly FakeNode _foreignRoot;
    private readonly FakeForeignDriver _foreignSelector;
    private readonly FakeInspectionDriver _host;
    private readonly FakeInspectionDriver _foreign;
    private readonly FakeWindowProbe _probe = new();
    private readonly ElementRegistry _registry = new(capacity: 500);
    private readonly ListLog _log = new();
    private readonly ManualTime _time = new();
    private readonly RoutedElementService _service;
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private DaemonServer? _server;
    private Task? _run;

    public MultiTechRoutingTests()
    {
        (_desktop, _foreignRoot) = FakeTree.WithForeign();
        _foreignSelector = new FakeForeignDriver(_foreignRoot);
        _host = new FakeInspectionDriver(new FakeDriver(_desktop), _desktop);
        _foreign = new FakeInspectionDriver(_foreignSelector, _foreignRoot)
        {
            Claim = w => w.Handle is 0x100 or 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None,
        };
        _probe.Windows[0x100] = (0, 77, "ForeignFrame");
        _probe.Windows[0x101] = (0x100, 77, "Chrome_RenderWidgetHostHWND");
        _probe.Windows[0x102] = (0x100, 77, "Pane");
        _probe.At = (x, y) => x is >= 0 and < 1000 ? y switch
        {
            >= 40 and < 540 => 0x101,
            >= 540 and < 800 => 0x102,
            >= 0 and < 40 => 0x100,
            _ => 0,
        } : 0;
        _service = new RoutedElementService(_host, [_foreign], _registry, _probe, _log, _time);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            _server.RequestShutdown();
            await _run!.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private async Task<NodeSummary> ChildAsync(string parentId, Func<NodeSummary, bool> predicate) =>
        (await _service.GetChildrenAsync(parentId, TreeView.Control, 0, 1000, Ct)).Nodes.Single(predicate);

    private async Task<NodeSummary> WindowAsync()
    {
        var root = Assert.Single(await _service.GetRootsAsync(TreeView.Control, Ct));
        return await ChildAsync(root.ElementId, n => n.AutomationId == "ForeignWindow");
    }

    // ---- tree --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Web_is_only_stitched_where_cdp_stitched_nothing_and_stays_an_alternate_tech()
    {
        // S28 (SPEC-PHASE6 §6.2): a browser with a DevTools endpoint and the extension shows its page once, through cdp.
        static FakeInspectionDriver Foreign(string tech)
        {
            var (_, root) = FakeTree.WithForeign();
            var selector = new FakeForeignDriver(root, tech);
            return new FakeInspectionDriver(selector, selector.Root)
            {
                CanClaimPrimary = false,
                Claim = w => w.Handle is 0x100 or 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None,
            };
        }

        var web = Foreign("web");
        var cdp = Foreign("cdp");
        var service = new RoutedElementService(_host, [web, cdp], new ElementRegistry(capacity: 500), _probe, _log, _time);
        async Task<IReadOnlyList<NodeSummary>> WindowChildrenAsync()
        {
            var root = Assert.Single(await service.GetRootsAsync(TreeView.Control, Ct));
            var window = (await service.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 1000, Ct)).Nodes.Single(n => n.AutomationId == "ForeignWindow");
            return (await service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 1000, Ct)).Nodes;
        }

        var children = await WindowChildrenAsync();
        Assert.Equal(["uia:ToolBar", "uia:ForeignHost", "uia:SecondHost", "cdp:Zweite Seite"], children.Select(n => $"{n.Tech}:{n.AutomationId ?? n.Name}"));
        Assert.Equal(["cdp"], (await service.GetChildrenAsync(children[1].ElementId, TreeView.Control, 0, 1000, Ct)).Nodes.Select(n => n.Tech));
        Assert.Equal(["cdp", "web"], children[1].AlternateTechs!.Order(StringComparer.Ordinal));

        // Without a DevTools endpoint the extension's content is stitched.
        cdp.Claim = _ => WindowClaim.None;
        service = new RoutedElementService(_host, [web, cdp], new ElementRegistry(capacity: 500), _probe, _log, _time);
        children = await WindowChildrenAsync();
        Assert.Equal("web:Zweite Seite", $"{children[^1].Tech}:{children[^1].Name}");
    }

    [Fact]
    public async Task Children_of_an_attach_point_end_with_its_stitched_entry_roots()
    {
        var window = await WindowAsync();
        var children = await _service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 1000, Ct);
        Assert.Equal(["uia:ToolBar", "uia:ForeignHost", "uia:SecondHost", "fake:Zweite Seite"],
            children.Nodes.Select(n => $"{n.Tech}:{n.AutomationId ?? n.Name}"));
        Assert.Equal(4, children.Total);

        var host = children.Nodes[1];
        var below = await _service.GetChildrenAsync(host.ElementId, TreeView.Control, 0, 1000, Ct);
        var document = Assert.Single(below.Nodes);
        Assert.Equal(("fake", "document", "Formular"), (document.Tech, document.Role, document.Name));

        // Paging runs over the combined list.
        var page = await _service.GetChildrenAsync(window.ElementId, TreeView.Control, 3, 5, Ct);
        Assert.Equal(("Zweite Seite", 4), (Assert.Single(page.Nodes).Name, page.Total));
    }

    [Fact]
    public async Task Alternate_techs_name_the_claiming_drivers_also_without_stitching()
    {
        _foreign.Claim = w => w.Handle switch
        {
            0x101 => new WindowClaim(ClaimLevel.Supplement, Stitch: true),
            0x102 => new WindowClaim(ClaimLevel.Supplement, Stitch: false), // like MSAA
            _ => WindowClaim.None,
        };
        var window = await WindowAsync();
        Assert.Null(window.AlternateTechs);
        var children = (await _service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 1000, Ct)).Nodes;
        Assert.Equal(["ToolBar", "ForeignHost", "SecondHost"], children.Select(n => n.AutomationId));
        Assert.Null(children[0].AlternateTechs);
        Assert.Equal(["fake"], children[1].AlternateTechs);
        Assert.Equal(["fake"], children[2].AlternateTechs);
        Assert.Empty((await _service.GetChildrenAsync(children[2].ElementId, TreeView.Control, 0, 1000, Ct)).Nodes);
    }

    [Fact]
    public async Task Path_of_a_foreign_element_runs_through_the_attach_point()
    {
        var save = _foreignRoot.Children[0].Descendants().Single(n => n.GetAttribute("attr.data-testid") == "save");
        var registered = _service.Register(save);
        Assert.Equal("fake", registered.Tech);

        var path = await _service.GetPathAsync(registered.ElementId, TreeView.Control, Ct);
        Assert.Equal(["uia:pane", "uia:window", "uia:pane", "fake:document", "fake:html", "fake:body", "fake:div", "fake:button"],
            path.Select(n => $"{n.Tech}:{n.Role}"));
        Assert.Equal("ForeignHost", path[2].AutomationId);
        Assert.Equal(registered.ElementId, path[^1].ElementId);
    }

    [Fact]
    public async Task Stale_foreign_elements_are_forgotten()
    {
        var save = _foreignRoot.Children[0].Descendants().Single(n => n.GetAttribute("attr.data-testid") == "save");
        var id = _service.Register(save).ElementId;
        _foreign.Stale.Add(save);
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.GetPropertiesAsync(id, Ct));
        _foreign.Stale.Clear();
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.GetPropertiesAsync(id, Ct)); // id dropped
    }

    // ---- hit test ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Hit_test_keeps_the_host_unless_a_driver_claims_the_window_primary()
    {
        var supplement = await _service.FromPointAsync(50, 115, Ct);
        Assert.Equal(("uia", "ForeignHost"), (supplement!.Node.Tech, supplement.Node.AutomationId));

        // Positive claims live as long as the window: a recreated window (same handle, new class) is asked again.
        _foreign.Claim = w => w.Handle == 0x101 ? new WindowClaim(ClaimLevel.Primary, Stitch: true) : WindowClaim.None;
        _probe.Windows[0x101] = (0x100, 77, "SunAwtCanvas");
        var primary = await _service.FromPointAsync(50, 115, Ct);
        Assert.Equal(("fake", "button", "Speichern"), (primary!.Node.Tech, primary.Node.Role, primary.Node.Name));
        Assert.StartsWith("fake" + RoutedElementService.KeySeparator, primary.IdentityKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_primary_claim_of_an_ancestor_window_counts_too()
    {
        _foreign.Claim = w => w.Handle == 0x100 ? new WindowClaim(ClaimLevel.Primary, Stitch: true) : WindowClaim.None;
        var hit = await _service.FromPointAsync(50, 115, Ct); // 0x101 is the deepest window, its parent 0x100 is claimed
        Assert.Equal("fake", hit!.Node.Tech);
    }

    [Fact]
    public async Task A_failing_foreign_driver_falls_back_to_the_host_and_is_logged_once()
    {
        _foreign.Claim = _ => new WindowClaim(ClaimLevel.Primary, Stitch: true);
        _foreign.FromPointFailure = new TimeoutException("endpoint does not answer");
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("uia", (await _service.FromPointAsync(50, 115, Ct))!.Node.Tech);
        }

        Assert.Single(_log.Lines, l => l.StartsWith("warn: fake driver failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Explicit_tech_is_strict_for_from_point_and_a_preference_for_the_picker()
    {
        var strict = await _service.FromPointAsync(50, 115, "fake", strict: true, Ct);
        Assert.Equal("fake", strict!.Node.Tech);
        Assert.Null(await _service.FromPointAsync(50, 10, "fake", strict: true, Ct)); // toolbar: no foreign content

        var preferred = await _service.FromPointAsync(50, 10, "fake", strict: false, Ct);
        Assert.Equal(("uia", "UiaSave"), (preferred!.Node.Tech, preferred.Node.AutomationId));

        var uia = await _service.FromPointAsync(50, 115, "uia", strict: true, Ct);
        Assert.Equal("uia", uia!.Node.Tech);
    }

    [Fact]
    public async Task Unknown_or_unavailable_tech_is_UnsupportedTech()
    {
        var unknown = await Assert.ThrowsAsync<UnsupportedTechException>(() => _service.FromPointAsync(1, 1, "java", strict: true, Ct));
        Assert.Contains("uia, fake", unknown.Message);

        _foreignSelector.Availability = DriverAvailability.Unavailable("no endpoint");
        var unavailable = await Assert.ThrowsAsync<UnsupportedTechException>(() => _service.FromPointAsync(1, 1, "fake", strict: false, Ct));
        Assert.Contains("no endpoint", unavailable.Message);
    }

    [Fact]
    public async Task Claims_are_cached_while_the_window_lives_and_negative_answers_expire()
    {
        _foreign.Claim = w => w.Handle == 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None;
        for (var i = 0; i < 3; i++)
        {
            await _service.FromPointAsync(50, 115, Ct);
            await _service.FromPointAsync(50, 600, Ct);
        }

        Assert.Equal(1, _foreign.ClaimCalls.Count(h => h == 0x101));
        Assert.Equal(1, _foreign.ClaimCalls.Count(h => h == 0x102));

        _time.Now += RoutedElementService.NegativeClaimLifetime;
        await _service.FromPointAsync(50, 115, Ct);
        await _service.FromPointAsync(50, 600, Ct);
        Assert.Equal(1, _foreign.ClaimCalls.Count(h => h == 0x101)); // positive: kept while the window lives
        Assert.Equal(2, _foreign.ClaimCalls.Count(h => h == 0x102)); // negative: asked again

        _probe.Windows[0x101] = (0x100, 78, "Chrome_RenderWidgetHostHWND"); // handle reused by another process
        await _service.FromPointAsync(50, 115, Ct);
        Assert.Equal(2, _foreign.ClaimCalls.Count(h => h == 0x101));
    }

    // ---- registry ------------------------------------------------------------------------------------------------------

    private sealed class Releasable(string name, List<string> released) : IReleasableHandle
    {
        public void Release() => released.Add(name);
    }

    [Fact]
    public void Registry_releases_dropped_handles_outside_the_lock()
    {
        var released = new List<string>();
        var registry = new ElementRegistry(capacity: 2);
        var a = new Releasable("a", released);
        var idA = registry.Register("k:a", a);
        Assert.Equal(idA, registry.Register("k:a", a)); // same handle again: nothing released
        Assert.Equal(idA, registry.Register("k:a", new Releasable("a2", released))); // replaced → old one released
        var idB = registry.Register("k:b", new Releasable("b", released));
        registry.Register("k:c", new Releasable("c", released)); // evicts a2 (least recently used)
        Assert.True(registry.Remove(idB));
        registry.Clear();
        Assert.Equal(["a", "a2", "b", "c"], released);
    }

    private sealed class Counted(string name, List<string> log) : IReleasableHandle
    {
        public void Retain() => log.Add("+" + name);

        public void Release() => log.Add("-" + name);
    }

    /// <summary>S17: every stored handle is retained exactly once and released exactly once (Java pins its objects with this).</summary>
    [Fact]
    public void Registry_retains_stored_handles_and_balances_every_retain_with_one_release()
    {
        var log = new List<string>();
        var registry = new ElementRegistry(capacity: 2);
        var a = new Counted("a", log);
        var idA = registry.Register("k:a", a);
        registry.Register("k:a", a); // the stored handle again: neither retained nor released
        registry.Register("k:a", new Counted("a2", log)); // replacement: new one retained, old one released
        var idB = registry.Register("k:b", new Counted("b", log));
        registry.Register("k:c", new Counted("c", log)); // evicts a2
        Assert.True(registry.Remove(idB));
        Assert.False(registry.TryGet(idA, out _));
        registry.Clear();
        Assert.Equal(["+a", "+a2", "-a", "+b", "+c", "-a2", "-b", "-c"], log);
        foreach (var name in new[] { "a", "a2", "b", "c" })
        {
            Assert.Equal(log.Count(l => l == "+" + name), log.Count(l => l == "-" + name));
        }
    }

    /// <summary>Review S14 (1): the same handle in a new router wrapper is no replacement; a new handle replaces (and releases) the old.</summary>
    [Fact]
    public async Task Router_releases_only_replaced_or_dropped_handles()
    {
        var released = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _foreign.Released = released;
        _foreign.CanonicalHandles = true;
        var save = _foreignRoot.Children[0].Descendants().Single(n => n.GetAttribute("attr.data-testid") == "save");
        var id = (await _service.FromPointAsync(50, 115, "fake", strict: true, Ct))!.Node.ElementId;
        Assert.Equal(id, (await _service.FromPointAsync(50, 115, "fake", strict: true, Ct))!.Node.ElementId);
        Assert.Equal(id, _service.Register(save).ElementId);
        Assert.Empty(released); // canonical handle found again: still in use, never released

        _foreign.CanonicalHandles = false; // like fresh Java Access Bridge references per call
        await _service.FromPointAsync(50, 115, "fake", strict: true, Ct);
        await _service.FromPointAsync(50, 115, "fake", strict: true, Ct);
        Assert.Equal(2, released.Count); // the canonical one, then the first fresh one – each replaced exactly once

        _foreign.Stale.Add(save);
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.DescribeAsync(id, Ct));
        Assert.Equal(3, released.Count); // the stale element's current handle
    }

    /// <summary>Review S14 (2): every driver's "no claim" expires on its own, even if another driver claims the window.</summary>
    [Fact]
    public async Task Negative_claims_expire_per_driver_even_when_another_driver_claims_the_window()
    {
        var late = new FakeInspectionDriver(new FakeForeignDriver(new FakeNode("#root"), tech: "late"), new FakeNode("#root"));
        var endpointUp = false;
        late.Claim = w => endpointUp && w.Handle == 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None;
        var service = new RoutedElementService(_host, [_foreign, late], _registry, _probe, _log, _time);
        var window = await ChildAsync(Assert.Single(await service.GetRootsAsync(TreeView.Control, Ct)).ElementId, n => n.AutomationId == "ForeignWindow");
        var host = (await service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 100, Ct)).Nodes.Single(n => n.AutomationId == "ForeignHost");
        Assert.Equal(["fake"], host.AlternateTechs);

        endpointUp = true;
        _time.Now += RoutedElementService.NegativeClaimLifetime;
        var again = await service.DescribeAsync(host.ElementId, Ct);
        Assert.Equal(["fake", "late"], again.AlternateTechs);
        Assert.Equal(1, _foreign.ClaimCalls.Count(h => h == 0x101)); // the positive claim was not asked again
    }

    /// <summary>Review S14 (5): a driver's own timeout (a cancellation it raised itself) falls back like any failure.</summary>
    [Fact]
    public async Task A_cancellation_raised_by_the_driver_itself_falls_back_to_the_host()
    {
        _foreign.Claim = _ => new WindowClaim(ClaimLevel.Primary, Stitch: true);
        _foreign.FromPointFailure = new TaskCanceledException("command timed out after 2 s");
        Assert.Equal("uia", (await _service.FromPointAsync(50, 115, Ct))!.Node.Tech);
        Assert.Equal("uia", (await _service.FromPointAsync(50, 115, "fake", strict: false, Ct))!.Node.Tech);
    }

    /// <summary>Review S14 (7): drivers that claim but are not ready are not offered as alternatives.</summary>
    [Fact]
    public async Task Unavailable_drivers_are_not_offered_as_alternate_techs()
    {
        _foreignSelector.Availability = DriverAvailability.Unavailable("no endpoint");
        var window = await WindowAsync();
        var host = (await _service.GetChildrenAsync(window.ElementId, TreeView.Control, 0, 100, Ct)).Nodes.Single(n => n.AutomationId == "ForeignHost");
        Assert.Null(host.AlternateTechs);
    }

    // ---- over the protocol ---------------------------------------------------------------------------------------------

    private async Task<UixClient> StartAsync()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, _service);
        _run = _server.RunAsync(CancellationToken.None);
        return await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "multitech-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
    }

    [Fact]
    public async Task Hello_reports_ready_drivers_and_the_state_of_all()
    {
        _foreignSelector.Availability = DriverAvailability.Unavailable("start the browser with --remote-debugging-port=0");
        await using var client = await StartAsync();
        Assert.Equal(["uia"], client.Server.Drivers);
        Assert.Equal(["uia:ready", "fake:unavailable"], client.Server.DriverStatus!.Select(s => $"{s.Tech}:{s.State.ToString().ToLowerInvariant()}"));
        Assert.Contains("remote-debugging-port", client.Server.DriverStatus![1].Detail);
    }

    [Fact]
    public async Task From_point_with_tech_over_rpc()
    {
        await using var client = await StartAsync();
        Assert.Equal("fake", (await client.ElementFromPointAsync(50, 115, "fake", Ct)).Node.Tech);
        var none = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementFromPointAsync(50, 10, "fake", Ct));
        Assert.Equal(UixErrorCodes.NotFound, none.Code);
        var unknown = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementFromPointAsync(50, 10, "sap", Ct));
        Assert.Equal(UixErrorCodes.UnsupportedTech, unknown.Code);
    }

    [Fact]
    public async Task Picker_prefers_the_requested_tech_and_picks_with_a_cross_tech_selector()
    {
        await using var client = await StartAsync();
        var unknown = await Assert.ThrowsAsync<UixRpcException>(() => client.PickerStartAsync("sap", Ct));
        Assert.Equal(UixErrorCodes.UnsupportedTech, unknown.Code);
        Assert.Equal(0, _platform.StartCount); // rejected before any hook was installed

        var hovers = System.Threading.Channels.Channel.CreateUnbounded<PickerHoverNotification>();
        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerHover += n => hovers.Writer.TryWrite(n);
        client.PickerPicked += n => picked.TrySetResult(n);
        await client.PickerStartAsync("fake", Ct);

        _platform.Input!.Move(50, 10); // toolbar: no foreign content → the UIA element
        Assert.Equal(("uia", "UiaSave"), await NextHoverAsync());
        _platform.Input.Move(50, 115);
        Assert.Equal(("fake", "Speichern"), await NextHoverAsync());
        Assert.Contains(_platform.Shown, s => s.Label.Contains("Speichern", StringComparison.Ordinal));

        _platform.Input.Click(150, 115);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(("fake", "Abbrechen"), (result.Node.Tech, result.Node.Name));
        Assert.Equal("window[aid=\"ForeignWindow\", process=\"foreign.exe\"] >> fake::button[name=\"Abbrechen\"]", result.Selector);
        Assert.True(result.Unique);
        Assert.Equal(["uia", "uia", "uia", "fake", "fake", "fake", "fake", "fake"], result.Ancestors.Select(n => n.Tech));
        Assert.Equal(["uia", "uia", "fake", "fake", "fake", "fake"], result.Model!.Segments.Select(s => s.Tech));

        async Task<(string, string?)> NextHoverAsync()
        {
            var n = (await hovers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct)).Node;
            return (n.Tech, n.AutomationId ?? n.Name);
        }
    }

    [Fact]
    public async Task Validate_generate_model_and_build_across_technologies_over_rpc()
    {
        await using var client = await StartAsync();
        var validate = await client.SelectorValidateAsync(new SelectorValidateParams
        {
            Text = "window[aid=\"ForeignWindow\"] >> fake::input[attr.type=\"checkbox\", attr.disabled]",
        }, Ct);
        var match = Assert.Single(validate.Matches);
        Assert.Equal(("fake", "agree"), (match.Tech, match.AutomationId));

        var generated = await client.SelectorGenerateAsync(match.ElementId, Ct);
        Assert.Equal("window[aid=\"ForeignWindow\", process=\"foreign.exe\"] >> fake::input[attr.id=\"agree\"]", generated.Text);
        var attributes = generated.Model.Segments[^1].Attributes;
        Assert.Equal(FilterOp.Exists, attributes.Single(a => a.Key == "attr.disabled").Op);

        var withPresence = generated.Model with
        {
            Segments = [.. generated.Model.Segments.Take(generated.Model.Segments.Count - 1),
                generated.Model.Segments[^1] with { Attributes = [.. attributes.Select(a => a.Key == "attr.disabled" ? a with { Included = true } : a)] }],
        };
        var built = await client.SelectorBuildAsync(withPresence, Ct);
        Assert.Equal("window[aid=\"ForeignWindow\", process=\"foreign.exe\"] >> fake::input[attr.disabled, attr.id=\"agree\"]", built.Text);
        Assert.Empty(built.Diagnostics);

        var model = await client.SelectorModelAsync(match.ElementId, built.Text, Ct);
        Assert.Empty(model.Diagnostics);
        Assert.True(model.Model.Segments[^1].Attributes.Single(a => a.Key == "attr.disabled").Included);

        var semantic = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> fake::div >> uia::button" }, Ct);
        Assert.Equal(0, semantic.Count);
        Assert.Contains(semantic.Diagnostics, d => d.Code == "UnsupportedTech");
    }

    /// <summary>S15 review: a driver that can only supplement UIA (CDP) is never asked for claims by hit tests without a tech.</summary>
    [Fact]
    public async Task Hit_tests_without_tech_do_not_ask_drivers_that_cannot_claim_primary()
    {
        _foreign.CanClaimPrimary = false;
        var service = new RoutedElementService(_host, [_foreign], _registry, _probe, _log, _time);
        var hit = await service.FromPointAsync(20, 10, Ct); // the toolbar button (no own window) in the claimed window 0x100
        Assert.Equal(("uia", "UiaSave"), (hit?.Node.Tech, hit?.Node.AutomationId));
        Assert.Empty(_foreign.ClaimCalls);

        var preferred = await service.FromPointAsync(50, 115, "fake", strict: false, Ct); // with a tech it is still asked directly
        Assert.Equal("fake", preferred?.Node.Tech);
    }

    /// <summary>
    /// S17: with a primary-capable driver (Java) next to a supplement-only one (CDP), hit tests without a tech ask only the former; a later
    /// full request (tree) still asks the other one, and the primary claim stays cached.
    /// </summary>
    [Fact]
    public async Task Hit_tests_without_tech_ask_only_primary_capable_drivers_when_several_are_registered()
    {
        _foreign.CanClaimPrimary = false;
        var (_, otherRoot) = FakeTree.WithForeign();
        var primary = new FakeInspectionDriver(new FakeForeignDriver(otherRoot, tech: "other"), otherRoot)
        {
            Claim = w => w.Handle == 0x102 ? new WindowClaim(ClaimLevel.Primary, Stitch: false) : WindowClaim.None,
        };
        var service = new RoutedElementService(_host, [_foreign, primary], _registry, _probe, _log, _time);
        await service.FromPointAsync(20, 10, Ct);
        await service.FromPointAsync(20, 600, Ct);
        Assert.Empty(_foreign.ClaimCalls);
        Assert.Contains(0x100L, primary.ClaimCalls);
        Assert.Contains(0x102L, primary.ClaimCalls);

        var claims = await service.ClaimsAsync(0x102, Ct); // full answer: the supplement-only driver is asked now
        Assert.Contains(0x102L, _foreign.ClaimCalls);
        Assert.Equal(ClaimLevel.Primary, claims.Single(c => ReferenceEquals(c.Driver, primary)).Claim.Level);
        Assert.Equal(1, primary.ClaimCalls.Count(h => h == 0x102)); // positive claim kept
    }
}
