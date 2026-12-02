using System.Text.Json;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S15 end to end: the real <c>uix.exe</c> daemon finds a private Edge (own temporary profile, <c>--remote-debugging-port=0</c>)
/// by automatic discovery – the listening loopback port of the process that owns the render widget – and selectors, generator,
/// properties, tree and status work across UIA and CDP. Auto-discovery also sends <c>GET /json/version</c> to loopback ports of other
/// Chromium/Electron processes of the user (read-only HTTP on 127.0.0.1); every selector here is anchored to the test page's window,
/// so no other browser is ever connected.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliCdpDesktopTests : IDisposable
{
    private const string Window = "window[process=\"msedge.exe\", name^=\"Uix Web TestApp\"]";
    private const string Save = Window + " >> cdp::button[attr.data-testid=\"save\"]";

    private readonly WebTestServer _server = new();
    private readonly EdgeSession _edge;

    public CliCdpDesktopTests()
    {
        CliDesktopTests.StopDaemon();
        try
        {
            _edge = EdgeSession.Launch(new EdgeLaunch([_server.Url("index.html")]));
        }
        catch
        {
            _server.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Run("stop");
        _edge.Dispose();
        _server.Dispose();
    }

    [Fact]
    public void Auto_discovery_finds_the_browser_and_selectors_cross_into_it()
    {
        // The first command auto-starts the daemon; the page loads asynchronously.
        JsonElement match = default;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            var validate = Run("validate", Save, "--json");
            if (validate.Exit == 0)
            {
                var result = JsonDocument.Parse(validate.Out).RootElement;
                Assert.Equal(1, result.GetProperty("count").GetInt32());
                match = result.GetProperty("matches")[0];
                break;
            }

            Assert.True(DateTime.UtcNow < deadline, $"no match: {validate.Out} {validate.Err}");
            Thread.Sleep(300);
        }

        Assert.Equal(("cdp", "button", "dom"), (match.GetProperty("tech").GetString(), match.GetProperty("role").GetString(), match.GetProperty("fw").GetString()));
        var id = match.GetProperty("elementId").GetString()!;

        var status = Run("status");
        Assert.Equal(0, status.Exit);
        Assert.Contains("drivers: uia, cdp", status.Out);
        Assert.Contains($"cdp: ready – http://127.0.0.1:{_edge.Port}", status.Out);

        var generated = Run("generate", id);
        Assert.Equal(0, generated.Exit);
        Assert.Contains(" >> cdp::button[attr.data-testid=\"save\"]", generated.Out);

        var props = Run("props", id);
        Assert.Equal(0, props.Exit);
        Assert.Contains("attr.data-testid", props.Out);
        Assert.Contains("Speichern", props.Out);

        var path = Run("path", id);
        Assert.Equal(0, path.Exit);
        Assert.Contains("cdp:document", path.Out);
        Assert.Contains("cdp:button", path.Out);

        var shadow = Run("validate", Window + " >> cdp::button[attr.data-testid=\"closed-inner\"]");
        Assert.Equal(0, shadow.Exit);
        var oop = Run("validate", Window + " >> cdp::button[attr.id=\"oop-btn\"]");
        Assert.Equal(0, oop.Exit);
        Assert.Equal(2, Run("validate", Window + " >> cdp::button[attr.id=\"nope\"]").Exit);
    }

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);
}
