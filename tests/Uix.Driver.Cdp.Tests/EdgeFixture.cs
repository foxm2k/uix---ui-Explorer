using System.Diagnostics;
using Uix.Client;
using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// A private Edge with the Web TestApp, the real UIA driver, the CDP driver (configured with exactly this Edge's endpoint, never
/// auto-discovering the user's browsers) behind the production router, and an in-process daemon with a client (S15 desktop
/// tests). Shared per test class; Edge, the server and the profile are cleaned up at the end.
/// </summary>
public abstract class EdgeFixture : IAsyncLifetime
{
    private readonly string _pipe = $"uix.test.cdp.{Guid.NewGuid():N}";
    private DaemonServer? _server;
    private Task? _run;

    internal WebTestServer Server { get; } = new();

    internal EdgeSession? Edge { get; private set; }

    internal UiaDriver Uia { get; } = new();

    internal CdpDriver Cdp { get; private set; } = null!;

    internal UiaElementService Service { get; private set; } = null!;

    internal FakePickerPlatform Platform { get; } = new();

    /// <summary>UIA selector of the Edge window (by its title).</summary>
    public virtual string Window => $"window[process=\"msedge.exe\", name^=\"{WindowTitle}\"]";

    private protected abstract EdgeLaunch Launch(WebTestServer server);

    /// <summary>Start of the window title (the first page's title).</summary>
    protected virtual string WindowTitle => "Uix Web TestApp";

    /// <summary>
    /// Selectors (relative to <see cref="Window"/>) that must match before tests run: UIA (Chromium builds its UIA tree on
    /// demand; AutomationId = HTML id) and CDP (the page has loaded), each with its minimum count.
    /// </summary>
    protected virtual IReadOnlyList<(string Selector, int Count)> Ready => [(" >> *[aid=\"cancel\"]", 1), (" >> cdp::*[attr.id=\"cancel\"]", 1), (" >> cdp::button[attr.id=\"oop-btn\"]", 1)];

    public async ValueTask InitializeAsync()
    {
        if (EdgeSession.EdgeExe is null)
        {
            return;
        }

        try
        {
            await StartAsync();
        }
        catch
        {
            await DisposeAsync(); // xUnit does not dispose a fixture whose initialization failed: never leak Edge or its profile
            throw;
        }
    }

    private async Task StartAsync()
    {
        Edge = EdgeSession.Launch(Launch(Server));
        Cdp = new CdpDriver(new CdpOptions { AutoDiscover = false, Endpoints = [CdpEndpoint.Loopback(Edge.Port)] });
        Service = new UiaElementService(Uia, new ElementRegistry(), foreign: [new CdpInspectionDriver(Cdp)]);
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), Platform, Service);
        _run = _server.RunAsync(CancellationToken.None);

        // Chromium creates its UIA tree after the first UIA request, and pages load asynchronously.
        await using var client = await ConnectAsync(CancellationToken.None);
        var sw = Stopwatch.StartNew();
        foreach (var (selector, count) in Ready)
        {
            while (true)
            {
                var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = Window + selector });
                if (result.Count >= count)
                {
                    break;
                }

                if (sw.Elapsed > TimeSpan.FromSeconds(30))
                {
                    throw new InvalidOperationException($"Edge page not ready: '{selector}' {result.Count} ({string.Join("; ", result.Diagnostics.Select(d => d.Message))}).");
                }

                await Task.Delay(200);
            }
        }

        await ReadyAsync(client);
    }

    /// <summary>Extra readiness checks of a fixture.</summary>
    protected virtual Task ReadyAsync(UixClient client) => Task.CompletedTask;

    /// <summary>Idempotent (a failed initialization already disposed; the failure tests dispose in <c>finally</c>).</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (_server is not null)
            {
                _server.RequestShutdown();
                await _run!.WaitAsync(TimeSpan.FromSeconds(5));
            }

            if (Cdp is not null)
            {
                await Cdp.DisposeAsync();
            }
        }
        finally
        {
            // Edge and its profile go away even if the daemon did not stop in time. Edge first: UIA workers still stuck in a call to a
            // hung page return once it is gone, so disposing the driver afterwards can join them instead of leaving them inside UI
            // Automation until the test host exits (S31 hardening, like ExtensionFixture).
            Edge?.Dispose();
            Uia.Dispose();
            Server.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    private int _disposed;

    internal Task<UixClient> ConnectAsync(CancellationToken cancellationToken) => UixClient.ConnectAsync(
        new UixClientOptions { ClientName = "cdp-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, cancellationToken);

    /// <summary>Skips the test if Edge is not installed.</summary>
    internal void RequireEdge()
    {
        if (Edge is null)
        {
            Assert.Skip("Microsoft Edge is not installed.");
        }
    }
}

/// <summary>The Web TestApp in an app window at scale 1.0, zoom 100 %.</summary>
public sealed class EdgeAppFixture : EdgeFixture
{
    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("index.html")]);
}

/// <summary>Scale 1.5 (<c>--force-device-scale-factor</c>).</summary>
public sealed class EdgeScaledFixture : EdgeFixture
{
    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("index.html")], Scale: 1.5, Width: 700, Height: 560);
}

/// <summary>Browser zoom 125 % (profile default zoom).</summary>
public sealed class EdgeZoomedFixture : EdgeFixture
{
    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("index.html")], ZoomPercent: 125);
}

/// <summary>Scale 1.5 and zoom 125 % together (devicePixelRatio 1.875).</summary>
public sealed class EdgeScaledZoomedFixture : EdgeFixture
{
    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("index.html")], Scale: 1.5, ZoomPercent: 125, Width: 700, Height: 560);
}

/// <summary>A normal browser window with two tabs: the Web TestApp and a second page (one of them in the background).</summary>
public sealed class EdgeTabsFixture : EdgeFixture
{
    /// <summary>The title names the active tab (and the number of others), so match the common prefix of both page titles.</summary>
    public override string Window => "window[process=\"msedge.exe\", class=\"Chrome_WidgetWin_1\", name^=\"Uix \"]";

    /// <summary>Only the active tab is in the UIA tree; both pages must be known to CDP.</summary>
    protected override IReadOnlyList<(string Selector, int Count)> Ready => [(" >> document", 1), (" > cdp::html", 2)];

    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("index.html"), server.OtherOrigin + "/second.html"], App: false);
}
