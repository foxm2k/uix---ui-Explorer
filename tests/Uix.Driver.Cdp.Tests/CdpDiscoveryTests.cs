using Uix.Core.Drivers;
using Uix.Driver.Cdp.Tests.Fakes;

namespace Uix.Driver.Cdp.Tests;

/// <summary>Endpoint parsing and configuration (loopback only), and the discovery of endpoints (SPEC-PHASE3 §6).</summary>
public sealed class CdpDiscoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("http://127.0.0.1:9222", "127.0.0.1:9222")]
    [InlineData("127.0.0.1:9222", "127.0.0.1:9222")]
    [InlineData("localhost:9333", "127.0.0.1:9333")]
    [InlineData("ws://127.0.0.1:9222/devtools/browser/abc", "127.0.0.1:9222")]
    [InlineData("http://[::1]:9222/", "[::1]:9222")]
    [InlineData("http://127.0.0.2:9222", "127.0.0.2:9222")]
    public void Loopback_endpoints_are_accepted(string text, string key)
    {
        Assert.True(CdpEndpoint.TryParse(text, out var endpoint, out var error), error);
        Assert.Equal(key, endpoint!.Key);
    }

    [Theory]
    [InlineData("http://192.168.1.20:9222")]
    [InlineData("http://example.com:9222")]
    [InlineData("0.0.0.0:9222")]
    [InlineData("http://127.0.0.1")] // no port
    [InlineData("https://127.0.0.1:9222")]
    [InlineData("127.0.0.1:99999")]
    [InlineData("")]
    public void Everything_else_is_refused(string text)
    {
        Assert.False(CdpEndpoint.TryParse(text, out var endpoint, out var error));
        Assert.Null(endpoint);
        Assert.NotNull(error);
    }

    [Fact]
    public void Config_file_and_environment_are_merged_and_non_loopback_entries_are_reported()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uix-config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              // comments are allowed
              "drivers": { "cdp": { "endpoints": ["http://127.0.0.1:9222", "http://10.0.0.5:9222"], "userDataDirs": ["C:\\temp\\profile"], "autoDiscover": false } }
            }
            """);
        try
        {
            var options = CdpOptions.Load(path, "localhost:9333; http://evil.example:1");
            Assert.Equal(["127.0.0.1:9222", "127.0.0.1:9333"], options.Endpoints.Select(e => e.Key));
            Assert.Equal([@"C:\temp\profile"], options.UserDataDirs);
            Assert.False(options.AutoDiscover);
            Assert.True(options.Enabled);
            Assert.Equal(2, options.Warnings.Count);
            Assert.All(options.Warnings, w => Assert.Contains("loopback", w, StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_or_broken_config_gives_defaults()
    {
        var missing = CdpOptions.Load(Path.Combine(Path.GetTempPath(), "does-not-exist.json"), "");
        Assert.Equal((true, true, 0), (missing.Enabled, missing.AutoDiscover, missing.Endpoints.Count));

        var path = Path.Combine(Path.GetTempPath(), $"uix-config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            Assert.Single(CdpOptions.Load(path, "").Warnings);
            File.WriteAllText(path, """{ "drivers": { "cdp": { "enabled": false } } }""");
            Assert.False(CdpOptions.Load(path, "").Enabled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("53211\n/devtools/browser/0b9c\n", 53211)]
    [InlineData("9222", 9222)]
    [InlineData("", null)]
    [InlineData("abc\n", null)]
    public void DevToolsActivePort_gives_a_loopback_endpoint(string content, int? port) =>
        Assert.Equal(port, CdpEndpoint.FromDevToolsActivePort(content)?.Port);

    [Fact]
    public async Task Auto_discovery_probes_the_loopback_ports_of_render_widget_processes_only()
    {
        var host = new FakeCdpHost();
        host.Widgets.Add(new RenderWidgetInfo(0x200, 77, 0x100, true, new NodeBounds(0, 0, 100, 100)));
        host.AddBrowser(9222, 77);
        host.Listeners.Add(new LoopbackListener(5000, 77)); // another port of the browser: not DevTools
        host.Listeners.Add(new LoopbackListener(9999, 1234)); // a process without render widgets
        host.Versions[9999] = FakeCdpHost.Version(9999);
        var discovery = new CdpDiscovery(new CdpOptions(), host);

        var all = await discovery.AllAsync(Ct);
        var endpoint = Assert.Single(all);
        Assert.Equal(("127.0.0.1:9222", 77, "Edg/139.0"), (endpoint.Endpoint.Key, endpoint.ProcessId, endpoint.Browser));
        Assert.DoesNotContain(host.HttpRequests, u => u.Port == 9999);
        Assert.Equal(DriverAvailability.Ready, discovery.Availability);

        Assert.Single(await discovery.ForProcessAsync(77, Ct));
        var probes = host.HttpRequests.Count;
        await discovery.ForProcessAsync(77, Ct); // cached: no new probe
        Assert.Equal(probes, host.HttpRequests.Count);
    }

    [Fact]
    public async Task Probe_accepts_only_loopback_browser_endpoints()
    {
        var endpoint = CdpEndpoint.Loopback(9222);
        Assert.NotNull(CdpDiscovery.Parse(endpoint, 1, FakeCdpHost.Version(9222)));
        Assert.Null(CdpDiscovery.Parse(endpoint, 1, FakeCdpHost.Version(9222, host: "192.168.0.2")));
        Assert.Null(CdpDiscovery.Parse(endpoint, 1, FakeCdpHost.Version(9333)));
        Assert.Null(CdpDiscovery.Parse(endpoint, 1, FakeCdpHost.Version(9222, path: "/6f1b2c"))); // a Node.js inspector, not a browser
        Assert.Null(CdpDiscovery.Parse(endpoint, 1, "<html>"));
        Assert.Null(CdpDiscovery.Parse(endpoint, 1, null));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Without_endpoint_the_driver_is_unavailable_with_a_hint()
    {
        var host = new FakeCdpHost();
        host.Widgets.Add(new RenderWidgetInfo(0x200, 77, 0x100, true, new NodeBounds(0, 0, 100, 100)));
        var discovery = new CdpDiscovery(new CdpOptions(), host);
        var availability = discovery.Availability;
        Assert.False(availability.IsReady);
        Assert.Contains("--remote-debugging-port=0", availability.Reason, StringComparison.Ordinal);
        Assert.Contains("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", availability.Reason, StringComparison.Ordinal);
        await using var driver = new CdpDriver(new CdpOptions(), host);
        Assert.False(await driver.ClaimsAsync(0x100, 77, "Chrome_WidgetWin_1", Ct)); // claims only with an endpoint
    }

    [Fact]
    public async Task Configured_endpoints_and_profile_folders_are_used_and_dead_ones_reported()
    {
        var host = new FakeCdpHost();
        host.AddBrowser(9444, 55); // no render widgets needed for configured endpoints
        host.Files[Path.Combine(@"C:\p", "DevToolsActivePort")] = "9444\n/devtools/browser/x";
        var options = new CdpOptions { AutoDiscover = false, Endpoints = [CdpEndpoint.Loopback(9555)], UserDataDirs = [@"C:\p"] };
        var discovery = new CdpDiscovery(options, host);
        var found = Assert.Single(await discovery.AllAsync(Ct));
        Assert.Equal((9444, 55), (found.Endpoint.Port, found.ProcessId));
        Assert.Equal([9555], discovery.Unreachable.Select(e => e.Port));
    }

    [Fact]
    public async Task Disabled_driver_claims_nothing_and_reports_why()
    {
        var host = new FakeCdpHost();
        host.Widgets.Add(new RenderWidgetInfo(0x200, 77, 0x100, true, new NodeBounds(0, 0, 100, 100)));
        host.AddBrowser(9222, 77);
        await using var driver = new CdpDriver(new CdpOptions { Enabled = false }, host);
        Assert.False(driver.Availability.IsReady);
        Assert.Contains("disabled", driver.StatusDetail, StringComparison.Ordinal);
        Assert.False(await driver.ClaimsAsync(0x100, 77, "Chrome_WidgetWin_1", Ct));
    }
}
