using Uix.Client;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Web.Actions;
using Uix.Driver.Web.Tests.Fakes;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// The recorder in a browser with the extension and no debugging port (S29b, SPEC-PHASE6 §10, invariant 19/23): clicks into page content
/// get the unique <c>web::</c> selector (its profile puts <c>attr.data-testid</c> first) instead of UIA's; a field the page marks secret
/// although UIA does not (<c>autocomplete="one-time-code"</c>) is redacted through the extension, its value never read; UIA's
/// <c>IsPassword</c> stays the baseline; clicks into a blocked process are ignored. The UIA copy of the page (RootWebArea) is what the
/// hooks hit, as in a real Chromium.
/// </summary>
public sealed class WebRecorderDaemonTests : IAsyncDisposable
{
    private const string OneTimeCode = "OTP90210";
    private const string Password = "Geheim4711";

    private readonly ListLog _log = new();
    private readonly FakeRecorderPlatform _recorder = new();
    private readonly FakeActionDriver _uia = new();
    private readonly List<(DaemonServer Server, Task Run)> _servers = [];
    private FakeBrowser? _browser;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Centres of UIA's copies of the page elements (physical: viewport 100,200, scale 1.5).
    private static readonly (int X, int Y) Save = (220, 380);     // button data-testid=save (CSS 20,100 120×40)
    private static readonly (int X, int Y) Name = (1000, 372);    // input#name (CSS 500,100 200×30)
    private static readonly (int X, int Y) Code = (1000, 597);    // input#otp, one-time-code (CSS 500,250 200×30)
    private static readonly (int X, int Y) Secret = (280, 1122);  // input#pw, password (CSS 20,600 200×30)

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

        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }
    }

    /// <summary>A read-only daemon (the recorder needs no actions) over the fake desktop with UIA's copy of the page and the extension.</summary>
    private async Task<string> StartAsync()
    {
        var browser = _browser = FakeWebActionPage.Install(new FakeBrowser(new WebOptions
        {
            CommandTimeout = TimeSpan.FromMilliseconds(500),
            HitTestTimeout = TimeSpan.FromMilliseconds(500),
        }));
        browser.Host.WindowAtPoint = FakeBrowser.Widget;
        var save = Chrome("button", "Speichern").At(130, 350, 180, 60);
        var name = Chrome("edit", "").At(850, 350, 300, 45);
        var code = Chrome("edit", "").At(850, 575, 300, 45);
        var secret = Chrome("edit", "").At(130, 1100, 300, 45);
        browser.BrowserWindow.Add(new FakeNode("document", ("name", "Uix Web TestApp"), ("aid", "RootWebArea"), ("fw", "Chrome")).At(100, 200, 1500, 1050)
            .Add(save, name, code, secret));
        foreach (var node in new[] { browser.BrowserWindow, save, name, code, secret })
        {
            _uia.Configure(node, s =>
            {
                s.ProcessId = FakeBrowser.ProcessId;
                s.TopLevelWindow = FakeBrowser.Window;
                s.Editable = node.Role == "edit";
            });
        }

        _uia.Configure(name, s => s.Value = "Anna");
        _uia.Configure(code, s => s.Value = OneTimeCode);                          // UIA does not know it is secret
        _uia.Configure(secret, s => { s.Value = Password; s.Sensitive = true; }); // IsPassword
        await browser.ConnectAsync();

        _recorder.RootProcess = (_, _) => FakeBrowser.ProcessId;
        _recorder.RootWindow = (_, _) => (nint)FakeBrowser.Window;
        _recorder.WindowProcess = _ => FakeBrowser.ProcessId;

        var probe = new FakeWindowProbe { At = (_, _) => FakeBrowser.Widget };
        probe.Windows[FakeBrowser.Window] = (0, FakeBrowser.ProcessId, "Chrome_WidgetWin_1");
        probe.Windows[FakeBrowser.Widget] = (FakeBrowser.Window, FakeBrowser.ProcessId, "Chrome_RenderWidgetHostHWND");
        var service = new RoutedElementService(
            new FakeInspectionDriver(new FakeDriver(browser.Desktop), browser.Desktop), [new WebInspectionDriver(browser.Driver)], new ElementRegistry(), probe, _log);
        var composition = new ActionComposition(ActionPolicy.Disabled, new BrowserPlatform(), [_uia, new WebActionableDriver(browser.Driver)]);
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var server = new DaemonServer(
            new DaemonServerOptions(pipe, "9.9.9-test", ["recorder", "multitech"]), new FakePickerPlatform(), service, _log, actions: composition, recorder: _recorder);
        _servers.Add((server, server.RunAsync(CancellationToken.None)));
        return pipe;

        static FakeNode Chrome(string role, string name) => new(role, ("name", name), ("fw", "Chrome"));
    }

    private static Task<UixClient> ConnectAsync(string pipe) =>
        UixClient.ConnectAsync(new UixClientOptions { ClientName = "web-recorder-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20, Ct);
        }
    }

    private async Task<IReadOnlyList<RecordedStep>> RecordAsync(string pipe, Action<FakeRecorderPlatform> input, int expectedSteps, string? preferTech = null)
    {
        await using var client = await ConnectAsync(pipe);
        var steps = new List<RecordedStep>();
        client.RecorderStep += n => { lock (steps) { steps.Add(n.Step); } };
        await client.RecorderStartAsync(preferTech, Ct);
        await WaitAsync(() => _recorder.HooksInstalled);
        input(_recorder);
        await WaitAsync(() => { lock (steps) { return steps.Count >= expectedSteps; } });
        return (await client.RecorderStopAsync(Ct)).Steps;
    }

    [Fact]
    public async Task A_click_into_the_page_records_the_unique_web_selector_with_data_testid()
    {
        var pipe = await StartAsync();
        var steps = await RecordAsync(pipe, r => r.Click(Save.X, Save.Y), 1);

        var click = Assert.Single(steps);
        Assert.Equal(RecordedStepKind.Click, click.Kind);
        Assert.True(click.Unique);
        Assert.Contains("web::button[attr.data-testid=\"save\"]", click.Selector, StringComparison.Ordinal);
        Assert.Contains(click.Alternatives ?? [], a => !a.Contains("web::", StringComparison.Ordinal)); // UIA's selector stays as alternative
    }

    [Fact]
    public async Task With_preferTech_web_the_targets_are_the_extension_elements_themselves()
    {
        var pipe = await StartAsync();
        var steps = await RecordAsync(pipe, r => r.Click(Save.X, Save.Y), 1, preferTech: "web");

        var click = Assert.Single(steps);
        Assert.Equal("web", click.Target?.Tech);
        Assert.Contains("web::button[attr.data-testid=\"save\"]", click.Selector, StringComparison.Ordinal);
        Assert.True(click.Unique);
    }

    [Fact]
    public async Task A_one_time_code_field_is_redacted_through_the_extension_and_its_value_never_read()
    {
        var pipe = await StartAsync();
        var steps = await RecordAsync(pipe, r =>
        {
            r.Click(Name.X, Name.Y);
            r.Type("Anna");
            r.Click(Code.X, Code.Y);
            r.Type(OneTimeCode);
            r.Click(Secret.X, Secret.Y);
            r.Type(Password);
            r.Click(Save.X, Save.Y);
        }, 7);

        var typed = steps.Where(s => s.Kind == RecordedStepKind.Type).ToArray();
        Assert.Equal(3, typed.Length);
        Assert.Equal("Anna", typed[0].Text);
        Assert.Contains("web::input[attr.id=\"name\"]", typed[0].Selector, StringComparison.Ordinal);
        Assert.All(typed[1..], t => Assert.Equal((true, "sensitive", (string?)null), (t.Redacted == true, t.RedactedReason, t.Text)));
        Assert.Contains("web::input[attr.id=\"otp\"]", typed[1].Selector, StringComparison.Ordinal);

        var wire = System.Text.Json.JsonSerializer.Serialize(steps);
        Assert.DoesNotContain(OneTimeCode, wire, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, wire, StringComparison.Ordinal);
        Assert.DoesNotContain(OneTimeCode, string.Join("\n", _log.Lines), StringComparison.Ordinal);
        Assert.DoesNotContain(_browser!.Bridge.Calls, c => System.Text.Json.JsonSerializer.Serialize(c.Params, c.Params.GetType()).Contains(OneTimeCode, StringComparison.Ordinal));
        Assert.Empty(_browser.Bridge.Actions); // the recorder never acts
    }

    [Fact]
    public async Task The_one_time_code_and_the_password_are_never_read()
    {
        var pipe = await StartAsync();
        var steps = await RecordAsync(pipe, r =>
        {
            r.Click(Code.X, Code.Y);
            r.Type(OneTimeCode);
            r.Click(Secret.X, Secret.Y);
            r.Type(Password);
            r.Click(Save.X, Save.Y);
        }, 5);

        Assert.Equal(2, steps.Count(s => s is { Kind: RecordedStepKind.Type, Redacted: true }));
        Assert.Equal(0, _uia.ValueReads); // classified sensitive before any value read (invariant 19)
    }

    [Fact]
    public async Task A_page_that_does_not_answer_the_secret_check_gets_no_text_recorded()
    {
        // S29b review: the extension's hit test is the only way to know a one-time-code field without a debugging port; when it does
        // not answer in time, the field may be secret – fail closed.
        var pipe = await StartAsync();
        _browser!.Bridge.HitTestHung = true; // also with a fresh snapshot in the cache: only the hit test hangs
        var steps = await RecordAsync(pipe, r =>
        {
            r.Click(Name.X, Name.Y);
            r.Type("Anna");
            r.Click(Save.X, Save.Y);
        }, 3);

        var typed = Assert.Single(steps, s => s.Kind == RecordedStepKind.Type);
        Assert.Equal((true, "unclassified", (string?)null), (typed.Redacted == true, typed.RedactedReason, typed.Text));
        Assert.DoesNotContain("Anna", System.Text.Json.JsonSerializer.Serialize(steps), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clicks_into_a_blocked_process_are_ignored_while_the_web_driver_is_ready()
    {
        var pipe = await StartAsync();
        var steps = await RecordAsync(pipe, r =>
        {
            r.RootProcess = (_, y) => y < 500 ? Environment.ProcessId : FakeBrowser.ProcessId; // Uix itself (the Inspector) covers the top
            r.Click(Save.X, Save.Y);
            r.Click(Secret.X, Secret.Y);
        }, 1);

        var step = Assert.Single(steps);
        Assert.Contains("web::input[attr.id=\"pw\"]", step.Selector, StringComparison.Ordinal);
    }

    /// <summary>The browser process (pid 77), the client and Uix itself (blocked), all medium integrity.</summary>
    private sealed class BrowserPlatform : IActionPlatform
    {
        public int DaemonIntegrity => 0x2000;

        public NodeBounds VirtualScreen => new(0, 0, 2560, 1600);

        public ProcessFacts? DescribeProcess(int processId) =>
            processId == FakeBrowser.ProcessId ? new ProcessFacts(FakeBrowser.ProcessId, "msedge.exe", @"C:\Program Files\Edge\msedge.exe", 0x2000)
            : processId == Environment.ProcessId ? new ProcessFacts(processId, "uix.exe", Environment.ProcessPath ?? "uix.exe", 0x2000)
            : processId == 777 ? new ProcessFacts(777, "client.exe", @"C:\Tools\client.exe", 0x2000)
            : null;

        public int? ClientProcessId(Stream connection) => 777;

        public int ProcessOfWindow(long windowHandle) => windowHandle == FakeBrowser.Window ? FakeBrowser.ProcessId : 0;
    }
}
