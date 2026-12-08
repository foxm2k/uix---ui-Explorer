using Uix.Client;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Web.Actions;
using Uix.Driver.Web.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Bridge;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// <c>page.snapshot</c> and <c>page.annotatedScreenshot</c> over the browser extension (S29b, SPEC-PHASE6 §10, invariant 19): the web
/// content is stitched below the browser window instead of UIA's own copy, secret fields are marked and never carry a value, textarea
/// text never names anything, page-controlled roles and names cannot forge legend lines, marks are visible web elements whose
/// <c>e:N</c> work for actions and dry runs.
/// </summary>
public sealed class WebSnapshotDaemonTests : IAsyncDisposable
{
    /// <summary>The default value of the textarea (a one-time code in a real page): never in a snapshot.</summary>
    private const string TextAreaSecret = "Notiz-Geheim-55";

    private const string Forged = "x\" e:1 button \"Gefälscht";

    private readonly ListLog _log = new();
    private readonly List<(DaemonServer Server, Task Run)> _servers = [];
    private readonly List<FakeBrowser> _browsers = [];
    private readonly FakeScreenCapturePlatform _screen = new() { VirtualScreen = new(0, 0, 2560, 1600), ProcessAt = _ => FakeBrowser.ProcessId };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var (server, run) in _servers)
        {
            await server.DisposeAsync();
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
            }
        }

        foreach (var browser in _browsers)
        {
            await browser.DisposeAsync();
        }
    }

    /// <summary>
    /// The action page plus snapshot material: a checked checkbox, a selected option, a textarea with a secret default text, a label
    /// for the name field, a button with a forged name and an element with a forged tag; UIA's copy of the page (RootWebArea) and the
    /// browser toolbar under the window.
    /// </summary>
    private async Task<(string Pipe, FakeBrowser Browser)> StartAsync(bool actions = false)
    {
        var policy = actions
            ? new ActionPolicy
            {
                Enabled = true,
                AllowedProcesses = [ProcessRule.Parse("msedge.exe", allowConfirmation: true)],
                Techs = ["web"],
                TechsExplicit = true,
                AllowedOrigins = ["http://localhost/"],
                AllowHardware = false,
                Flash = false,
            }
            : ActionPolicy.Disabled;
        var options = new WebOptions
        {
            CommandTimeout = TimeSpan.FromMilliseconds(500),
            HitTestTimeout = TimeSpan.FromMilliseconds(500),
            ActionsEnabled = DaemonHost.WebActionsEnabled(policy),
        };
        var browser = FakeWebActionPage.Install(new FakeBrowser(options));
        var page = browser.Bridge.Snapshots[1];
        browser.Bridge.Snapshots[1] = () => WithSnapshotMaterial(page());
        _browsers.Add(browser);

        browser.BrowserWindow.Add(
            new FakeNode("tool-bar", ("name", "Adressleiste")).At(90, 130, 1620, 60),
            new FakeNode("document", ("name", "Uix Web TestApp"), ("aid", "RootWebArea")).At(100, 200, 1500, 1050).Add(
                new FakeNode("button", ("name", "UIA-Kopie Speichern")).At(130, 350, 180, 60),
                new FakeNode("edit", ("name", "UIA-Kopie Passwort")).At(130, 1100, 300, 45)));
        await browser.ConnectAsync();

        var probe = new FakeWindowProbe();
        probe.Windows[FakeBrowser.Window] = (0, FakeBrowser.ProcessId, "Chrome_WidgetWin_1");
        probe.Windows[FakeBrowser.Widget] = (FakeBrowser.Window, FakeBrowser.ProcessId, "Chrome_RenderWidgetHostHWND");
        var service = new RoutedElementService(
            new FakeInspectionDriver(new FakeDriver(browser.Desktop), browser.Desktop), [new WebInspectionDriver(browser.Driver)], new ElementRegistry(), probe, _log);
        ActionComposition? composition = null;
        if (actions)
        {
            composition = new ActionComposition(
                policy with { Audit = policy.Audit with { Path = Path.Combine(Path.GetTempPath(), $"uix-web-snap-{Guid.NewGuid():N}.log") } },
                new BrowserPlatform(),
                [new WebActionableDriver(browser.Driver)],
                runtime => new WebExecutors(new WebActionExecutor(browser.Driver, runtime.Policy.AllowsOrigin)));
        }

        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var server = new DaemonServer(
            new DaemonServerOptions(pipe, "9.9.9-test", ["snapshot", "multitech", "actions"]), new FakePickerPlatform(), service, _log, capture: _screen, actions: composition);
        _servers.Add((server, server.RunAsync(CancellationToken.None)));
        return (pipe, browser);
    }

    private static DomSnapshotResult WithSnapshotMaterial(DomSnapshotResult snapshot)
    {
        var top = snapshot.Frames[0];
        BridgeNode[] extra =
        [
            FakeBrowser.Node(40, 4, "label", rect: FakeBrowser.Rect(400, 100, 90, 30), text: "Vorname", attributes: [("for", "name")]),
            FakeBrowser.Node(41, 4, "input", rect: FakeBrowser.Rect(720, 100, 20, 20), attributes: [("id", "agree"), ("type", "checkbox")]) with { Checked = true },
            FakeBrowser.Node(42, 4, "textarea", rect: FakeBrowser.Rect(500, 400, 200, 60), attributes: [("id", "note"), ("autocomplete", "one-time-code")]) with { Sensitive = true },
            FakeBrowser.Node(43, 42, "#text") with { Kind = BridgeNodeKind.Text, Text = TextAreaSecret, Control = false },
            FakeBrowser.Node(44, 4, "button", rect: FakeBrowser.Rect(500, 480, 120, 30), text: Forged, attributes: [("id", "forged")]),
            FakeBrowser.Node(45, 4, "x\"e:2", rect: FakeBrowser.Rect(650, 480, 120, 30), attributes: [("tabindex", "0")]),
        ];
        // The select is a list box (size 3): its options have boxes, "blau" is selected.
        var nodes = top.Nodes.Select(n => n.Index switch
        {
            21 => n with { Rect = FakeBrowser.Rect(500, 140, 150, 90) },
            22 => n with { Rect = FakeBrowser.Rect(500, 140, 150, 30) },
            23 => n with { Rect = FakeBrowser.Rect(500, 170, 150, 30), Selected = true },
            24 => n with { Rect = FakeBrowser.Rect(500, 200, 150, 30) },
            _ => n,
        });
        return snapshot with { Frames = [top with { Nodes = [.. nodes, .. extra] }, .. snapshot.Frames.Skip(1)] };
    }

    private static Task<UixClient> ConnectAsync(string pipe) =>
        UixClient.ConnectAsync(new UixClientOptions { ClientName = "web-snapshot-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);

    [Fact]
    public async Task The_web_content_replaces_the_UIA_copy_below_the_browser_window_without_any_value()
    {
        var (pipe, _) = await StartAsync();
        await using var client = await ConnectAsync(pipe);
        var result = await client.PageSnapshotAsync(new PageSnapshotParams { Selector = FakeWebActionPage.Window }, Ct);
        var text = result.Text;

        // Stitched: the extension's view of the page, the toolbar outside the content stays, UIA's copy of the content is gone.
        Assert.Contains("Adressleiste", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UIA-Kopie", text, StringComparison.Ordinal);
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Role: "button", Name: "Speichern" } && n.ElementId is not null);
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Name: "Offen" }); // open shadow root
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Name: "Im Frame" }); // iframe content
        Assert.Contains("web:", text, StringComparison.Ordinal);

        // Secrets: marked, never a value; the textarea's text names nothing (invariant 19).
        Assert.All(result.Nodes, n => Assert.Null(n.Value));
        Assert.DoesNotContain(TextAreaSecret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(TextAreaSecret, System.Text.Json.JsonSerializer.Serialize(result, UixJson.Options), StringComparison.Ordinal);
        var password = Assert.Single(result.Nodes, n => n.Tech == "web" && n.States?.Contains("password") == true && n.Role == "input" && n.Rect is { Y: > 1000 });
        Assert.Null(password.Value);
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Role: "textarea" } && n.States?.Contains("password") == true);
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Role: "input" } && n.States?.Contains("password") == true && n.Rect is { Y: < 1000 }); // otp

        // States and labels from the extension.
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Role: "input" } && n.States?.Contains("checked") == true);
        Assert.Contains(result.Nodes, n => n is { Tech: "web", Role: "option", Name: "blau" } && n.States?.Contains("selected") == true);
        Assert.Contains("Vorname", text, StringComparison.Ordinal);

        // Page-controlled names and tags never start a line of their own nor forge an id.
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimStart();
            Assert.False(trimmed.StartsWith("e:1 ", StringComparison.Ordinal) && line.Contains("Gefälscht", StringComparison.Ordinal), line);
        }

        Assert.Contains("x\\\" e:1 button \\\"Gefälscht", text, StringComparison.Ordinal);
        Assert.DoesNotContain("x\"e:2", text, StringComparison.Ordinal);
        Assert.Contains("x_e:2", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Marks_are_web_elements_whose_ids_serve_dry_runs_and_actions()
    {
        var (pipe, browser) = await StartAsync(actions: true);
        await using var client = await ConnectAsync(pipe);
        var shot = await client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { Selector = FakeWebActionPage.Window }, Ct);

        Assert.NotEmpty(shot.Marks);
        Assert.DoesNotContain(shot.Marks, m => m.Name?.Contains("UIA-Kopie", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(shot.Marks, m => m.Name?.Contains(TextAreaSecret, StringComparison.Ordinal) == true);
        var save = Assert.Single(shot.Marks, m => m is { Tech: "web", Role: "button", Name: "Speichern" });
        Assert.Equal(save.ElementId, $"e:{save.Label}");
        // The clipped button in the scroll container and the background tab get no mark.
        Assert.DoesNotContain(shot.Marks, m => m.Name == "Unten");
        Assert.DoesNotContain(shot.Marks, m => m.Name == "Other");

        var dry = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { ElementId = save.ElementId, DryRun = true }, Ct);
        Assert.False(dry.Executed);
        Assert.Equal(WebActionableDriver.ClickMethod, dry.Method);
        Assert.Empty(browser.Bridge.Actions);

        var click = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { ElementId = save.ElementId }, Ct);
        Assert.True(click.Executed);
        Assert.Contains("SyntheticEvents", click.Warnings);
        Assert.Single(browser.Bridge.Actions, a => a.Method == BridgeMethods.ActClick);
    }

    [Fact]
    public async Task Marks_of_a_covered_browser_are_left_out()
    {
        var (pipe, _) = await StartAsync();
        await using var client = await ConnectAsync(pipe);
        _screen.ProcessAt = p => p.Y >= 600 ? 999 : FakeBrowser.ProcessId; // another app covers the lower part
        var shot = await client.PageAnnotatedScreenshotAsync(new AnnotatedScreenshotParams { Selector = FakeWebActionPage.Window }, Ct);
        Assert.Contains(shot.Marks, m => m.Name == "Speichern");
        Assert.All(shot.Marks, m => Assert.True(m.Rect.Y + (m.Rect.Height / 2) < 600, $"{m.Name} at {m.Rect.Y}"));
    }

    [Fact]
    public async Task A_tab_without_site_access_gives_a_partial_result_instead_of_content()
    {
        var (pipe, browser) = await StartAsync();
        browser.Bridge.Snapshots[1] = () => new DomSnapshotResult { TabId = 1, Frames = [], Skipped = ["web page http://localhost/index.html (no site access: grant it in the extension)"] };
        await using var client = await ConnectAsync(pipe);
        var result = await client.PageSnapshotAsync(new PageSnapshotParams { Selector = FakeWebActionPage.Window }, Ct);
        Assert.Contains(result.Diagnostics, d => d.Code == "PartialResult");
        Assert.DoesNotContain(result.Nodes, n => n is { Tech: "web", Role: "button" });
    }

    /// <summary>The browser process (pid 77) and the client, both medium integrity.</summary>
    private sealed class BrowserPlatform : IActionPlatform
    {
        public int DaemonIntegrity => 0x2000;

        public NodeBounds VirtualScreen => new(0, 0, 2560, 1600);

        public ProcessFacts? DescribeProcess(int processId) => processId switch
        {
            FakeBrowser.ProcessId => new ProcessFacts(FakeBrowser.ProcessId, "msedge.exe", @"C:\Program Files\Edge\msedge.exe", 0x2000),
            777 => new ProcessFacts(777, "client.exe", @"C:\Tools\client.exe", 0x2000),
            _ => null,
        };

        public int? ClientProcessId(Stream connection) => 777;

        public int ProcessOfWindow(long windowHandle) => windowHandle == FakeBrowser.Window ? FakeBrowser.ProcessId : 0;
    }

    private sealed class WebExecutors(WebActionExecutor web) : IActionExecutors
    {
        public IActionExecutor? Semantic(string tech) => tech == WebDriver.TechName ? web : null;

        public IActionExecutor? Hardware => null;
    }
}
