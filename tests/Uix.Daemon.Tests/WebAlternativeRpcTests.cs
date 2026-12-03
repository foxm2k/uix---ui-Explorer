using System.Diagnostics;
using Uix.Client;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// S18 (SPEC-PHASE3 §5.2): <c>selector.generate</c> offers the CDP selector of the DOM element at the centre of a UIA element in
/// Chromium content as first alternative – only with matching rectangles, a ready driver and a unique CDP selector, within its
/// own budget, and never at the cost of the UIA selector. Fake trees: <see cref="FakeTree.WithForeign"/> with the foreign
/// driver as <c>cdp</c>; the UIA button "Web Speichern" (<c>fw = Chrome</c>) lies on the DOM button <c>data-testid=save</c>.
/// </summary>
public sealed class WebAlternativeRpcTests : IAsyncDisposable
{
    // The fake tree has a second page with data-testid=save, so the fake generator picks the text.
    private const string WebSelector = " >> cdp::button[text=\"Speichern\"]";

    private readonly FakeNode _uiaButton = new FakeNode("button", ("name", "Web Speichern"), ("fw", "Chrome")).At(10, 100, 100, 30);
    private readonly FakeForeignDriver _cdpSelector;
    private readonly FakeInspectionDriver _cdp;
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly RoutedElementService _service;
    private DaemonServer? _server;
    private Task? _run;

    public WebAlternativeRpcTests()
    {
        var (desktop, foreignRoot) = FakeTree.WithForeign();
        desktop.Descendants().Single(n => n.GetAttribute("aid") == "ForeignHost").Add(_uiaButton);
        _cdpSelector = new FakeForeignDriver(foreignRoot, tech: "cdp");
        var host = new FakeInspectionDriver(new FakeDriver(desktop), desktop);
        _cdp = new FakeInspectionDriver(_cdpSelector, foreignRoot)
        {
            CanClaimPrimary = false,
            Claim = w => w.Handle is 0x100 or 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None,
        };
        var probe = new FakeWindowProbe();
        probe.Windows[0x100] = (0, 77, "ForeignFrame");
        probe.Windows[0x101] = (0x100, 77, "Chrome_RenderWidgetHostHWND");
        probe.Windows[0x102] = (0x100, 77, "Pane");
        probe.At = (x, y) => x is >= 0 and < 1000 ? y switch
        {
            >= 40 and < 540 => 0x101,
            >= 540 and < 800 => 0x102,
            >= 0 and < 40 => 0x100,
            _ => 0,
        } : 0;
        _service = new RoutedElementService(host, [_cdp], new ElementRegistry(capacity: 500), probe, new ListLog(), new ManualTime());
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

    private async Task<UixClient> StartAsync()
    {
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, _service);
        _run = _server.RunAsync(CancellationToken.None);
        return await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "web-alternative-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
    }

    private static async Task<string> UiaButtonIdAsync(UixClient client)
    {
        var found = await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window >> button[name=\"Web Speichern\"]" }, Ct);
        return Assert.Single(found.Matches).ElementId;
    }

    [Fact]
    public async Task Cdp_selector_is_the_first_alternative_and_the_uia_selector_stays()
    {
        await using var client = await StartAsync();
        var generated = await client.SelectorGenerateAsync(await UiaButtonIdAsync(client), Ct);
        Assert.True(generated.Unique);
        Assert.DoesNotContain("cdp::", generated.Text, StringComparison.Ordinal);
        Assert.Equal("uia", generated.Model.Segments[^1].Tech);
        Assert.EndsWith(WebSelector, generated.Alternatives[0], StringComparison.Ordinal);
        Assert.True(generated.Alternatives.Count <= 3);
        Assert.Equal((60, 115), Assert.Single(_cdp.FromPointCalls)); // centre of the UIA rectangle
        var check = await client.SelectorValidateAsync(new SelectorValidateParams { Text = generated.Alternatives[0] }, Ct);
        var web = Assert.Single(check.Matches);
        Assert.Equal(("cdp", 10, 100), (web.Tech, web.Rect!.X, web.Rect.Y));
    }

    [Fact]
    public async Task No_alternative_when_the_dom_element_has_another_rectangle()
    {
        _uiaButton.At(10, 100, 140, 30); // the DOM button is 100 wide: an enclosing/inner element, not this one
        await using var client = await StartAsync();
        var generated = await client.SelectorGenerateAsync(await UiaButtonIdAsync(client), Ct);
        Assert.Single(_cdp.FromPointCalls);
        Assert.DoesNotContain(generated.Alternatives, a => a.Contains("cdp::", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_hit_test_without_chromium_content_or_a_ready_driver()
    {
        _uiaButton.Set("fw", "WPF");
        await using var client = await StartAsync();
        var id = await UiaButtonIdAsync(client);
        Assert.DoesNotContain((await client.SelectorGenerateAsync(id, Ct)).Alternatives, a => a.Contains("cdp::", StringComparison.Ordinal));

        _uiaButton.Set("fw", "Chrome");
        _cdpSelector.Availability = DriverAvailability.Unavailable("no endpoint");
        Assert.DoesNotContain((await client.SelectorGenerateAsync(id, Ct)).Alternatives, a => a.Contains("cdp::", StringComparison.Ordinal));
        Assert.Empty(_cdp.FromPointCalls);
    }

    [Fact]
    public async Task A_failing_or_slow_browser_costs_only_the_alternative()
    {
        await using var client = await StartAsync();
        var id = await UiaButtonIdAsync(client);
        _cdp.FromPointFailure = new TimeoutException("renderer hangs");
        var failed = await client.SelectorGenerateAsync(id, Ct);
        Assert.True(failed.Unique);
        Assert.DoesNotContain(failed.Alternatives, a => a.Contains("cdp::", StringComparison.Ordinal));

        _cdp.FromPointFailure = null;
        _cdp.FromPointDelay = TimeSpan.FromSeconds(30);
        var sw = Stopwatch.StartNew();
        var slow = await client.SelectorGenerateAsync(id, Ct);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"generate waited {sw.Elapsed} for the alternative (budget 1.5 s)");
        Assert.True(slow.Unique);
        Assert.DoesNotContain(slow.Alternatives, a => a.Contains("cdp::", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancelling_the_request_cancels_the_alternative_too()
    {
        await using var client = await StartAsync();
        var id = await UiaButtonIdAsync(client);
        _cdp.FromPointDelay = TimeSpan.FromSeconds(30);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = client.SelectorGenerateAsync(id, cancel.Token);
        await Wait.UntilAsync(() => !_cdp.FromPointCalls.IsEmpty, TimeSpan.FromSeconds(5), "the hit test started");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<Exception>(() => pending.WaitAsync(TimeSpan.FromSeconds(3), Ct));
    }
}
