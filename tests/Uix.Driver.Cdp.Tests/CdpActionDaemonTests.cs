using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Daemon.Windows;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Driver.Cdp.Actions;
using Uix.Driver.Cdp.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// CDP actions through a real daemon pipe against the scripted browser (S21a, AK-C4/AK-G1): a read-only daemon never sends an
/// action-tier command (not even for dry runs), a daemon with actions clicks/types/selects in the page, and the guard applies
/// <c>allowedOrigins</c>, <c>sensitiveInput</c>, techs and modes; typed text appears in no log, audit line or answer.
/// </summary>
public sealed class CdpActionDaemonTests : IAsyncDisposable
{
    private const string Secret = "S3cr3t-Pa55w0rd-xyz";
    private const string Plain = "Klartext-4711-abc";

    private readonly FakeWeb _web = FakeActionPage.Install(new FakeWeb());
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cdp-action-tests", Guid.NewGuid().ToString("N"));
    private readonly ListLog _log = new();
    private readonly List<(DaemonServer Server, Task Run)> _servers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string AuditPath => Path.Combine(_directory, "actions.log");

    private string AuditText => File.Exists(AuditPath) ? File.ReadAllText(AuditPath) : "";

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

        await _web.Driver.DisposeAsync();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Selector(string inner) => $"{FakeActionPage.Window} >> cdp::{inner}";

    private static ActionPolicy Allow(Func<ActionPolicy, ActionPolicy>? change = null)
    {
        var policy = new ActionPolicy { Enabled = true, AllowedProcesses = [ProcessRule.Parse("msedge.exe", allowConfirmation: true)] };
        return change is null ? policy : change(policy);
    }

    /// <summary>A daemon over the fake desktop (UIA side) with the CDP driver and its action pipeline, on a private pipe.</summary>
    private string Start(ActionPolicy policy)
    {
        Directory.CreateDirectory(_directory);
        var probe = new FakeWindowProbe();
        probe.Windows[FakeWeb.Window] = (0, FakeWeb.ProcessId, "Chrome_WidgetWin_1");
        probe.Windows[FakeWeb.Widget] = (FakeWeb.Window, FakeWeb.ProcessId, "Chrome_RenderWidgetHostHWND");
        var service = new RoutedElementService(
            new FakeInspectionDriver(_web.HostDriver, _web.Desktop), [new CdpInspectionDriver(_web.Driver)], new ElementRegistry(), probe, _log);
        var composition = new ActionComposition(
            policy with { Audit = policy.Audit with { Path = AuditPath }, Flash = false },
            new BrowserPlatform(),
            [new CdpActionableDriver(_web.Driver)],
            _ => new CdpExecutors(new CdpActionExecutor(_web.Driver)));
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var server = new DaemonServer(new DaemonServerOptions(pipe, "9.9.9-test", ["actions", "multitech"]), new FakePickerPlatform(), service, _log, actions: composition);
        _servers.Add((server, server.RunAsync(CancellationToken.None)));
        return pipe;
    }

    private static async Task<ActionResult> InvokeAsync(string pipe, string method, object parameters)
    {
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "cdp-action-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
        return await client.InvokeAsync<ActionResult>(method, parameters, Ct);
    }

    /// <summary>One raw request; the raw answer line (for full-text searches).</summary>
    private static async Task<string> RawAsync(string pipe, string method, string paramsJson)
    {
        await using var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await stream.ConnectAsync(Ct);
        var line = Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""" + "\n");
        await stream.WriteAsync(line, Ct);
        await stream.FlushAsync(Ct);
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadLineAsync(Ct) ?? "";
    }

    private static (int Code, string Message, JsonElement? Data) Error(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        var error = document.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString()!,
            error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data.Clone() : null);
    }

    private static string Escape(string selector) => selector.Replace("\"", "\\\"", StringComparison.Ordinal);

    // ---- AK-G1/AK-C4: read-only ----

    [Fact]
    public async Task Read_only_daemon_never_sends_an_action_command_to_the_browser()
    {
        var pipe = Start(ActionPolicy.Disabled);
        var go = Escape(Selector("button[attr.id=\"go\"]"));
        var name = Escape(Selector("input[attr.id=\"name\"]"));
        var color = Escape(Selector("select[attr.id=\"color\"]"));
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionClick, $$"""{"selector":"{{go}}"}"""),
                     (UixMethods.ActionClick, $$"""{"selector":"{{go}}","button":"right","clickCount":2}"""),
                     (UixMethods.ActionType, $$"""{"selector":"{{name}}","text":"{{Secret}}"}"""),
                     (UixMethods.ActionSendKeys, $$"""{"selector":"{{name}}","keys":"Ctrl+A"}"""),
                     (UixMethods.ActionInvoke, $$"""{"selector":"{{go}}"}"""),
                     (UixMethods.ActionSelect, $$"""{"selector":"{{color}}","itemText":"blau"}"""),
                     (UixMethods.ActionFocus, $$"""{"selector":"{{name}}"}"""),
                 })
        {
            Assert.Equal(UixErrorCodes.ActionsDisabled, Error(await RawAsync(pipe, method, json)).Code);
        }

        // Dry runs resolve and check the target (read tier only) – still no action command.
        var dry = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.id=\"go\"]"), DryRun = true });
        Assert.Equal((false, "actionsDisabled", Protocol.Dtos.ActionMode.Semantic, CdpActionableDriver.InputMethod), (dry.Executed, dry.Policy, dry.Mode, dry.Method));
        Assert.Contains(dry.Checks, c => c is { Name: "receivesEvents", Passed: true });
        var far = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.id=\"far\"]"), DryRun = true });
        Assert.Contains(far.Checks, c => c.Name == "needsScroll");
        var select = await InvokeAsync(pipe, UixMethods.ActionSelect, new SelectParams { Selector = Selector("select[attr.id=\"color\"]"), ItemText = "blau", DryRun = true });
        Assert.Equal(CdpActionableDriver.SelectOptionMethod, select.Method);

        Assert.Contains(CdpMethods.DomSnapshotCaptureSnapshot, _web.Browser.Methods); // the browser was used …
        Assert.Empty(_web.Browser.ActionMethods); // … but only through the read tier
        Assert.DoesNotContain(_web.Browser.Methods, m => m.StartsWith("Input.", StringComparison.Ordinal));
        Assert.Empty(_web.Browser.Events);
        Assert.DoesNotContain(Secret, AuditText, StringComparison.Ordinal);
    }

    // ---- with actions ----

    [Fact]
    public async Task Daemon_with_actions_clicks_types_and_selects_in_the_page()
    {
        var pipe = Start(Allow());
        var click = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.data-testid=\"sh-btn\"]") });
        Assert.Equal((true, Protocol.Dtos.ActionMode.Semantic, CdpActionableDriver.InputMethod), (click.Executed, click.Mode, click.Method));
        Assert.Equal(FakeActionPage.ById(_web, "sh-btn").BackendNodeId, _web.Browser.Events.Single(e => e.Kind == "mouseReleased").Node);

        var type = await InvokeAsync(pipe, UixMethods.ActionType, new TypeParams { Selector = Selector("input[attr.id=\"oop-in\"]"), Text = Plain });
        Assert.Equal((true, CdpActionableDriver.InsertTextMethod, (bool?)true), (type.Executed, type.Method, type.Verified));
        Assert.Equal(Plain, FakeActionPage.ById(_web, "oop-in").InputValue);

        var select = await InvokeAsync(pipe, UixMethods.ActionSelect, new SelectParams { Selector = Selector("select[attr.id=\"color\"]"), ItemText = "blau" });
        Assert.Equal((true, (bool?)true), (select.Executed, select.Verified));

        var focus = await InvokeAsync(pipe, UixMethods.ActionFocus, new FocusParams { Selector = Selector("input[attr.id=\"name\"]") });
        Assert.Equal((CdpActionableDriver.FocusMethod, (bool?)true), (focus.Method, focus.Verified));

        // Hardware input only on request: "auto" always takes the page events for cdp.
        var right = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.id=\"go\"]"), Button = MouseButton.Right, DryRun = true });
        Assert.Equal(Protocol.Dtos.ActionMode.Semantic, right.Mode);

        Assert.DoesNotContain(Plain, AuditText, StringComparison.Ordinal);
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Plain, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Covered_and_disabled_elements_are_not_actionable_and_nothing_is_sent()
    {
        var pipe = Start(Allow());
        var covered = Error(await RawAsync(pipe, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[attr.id=\"covered\"]"))}}","timeoutMs":300}"""));
        Assert.Equal((UixErrorCodes.NotActionable, "occluded"), (covered.Code, covered.Data?.GetProperty("reason").GetString()));
        var disabled = Error(await RawAsync(pipe, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[attr.id=\"off\"]"))}}","timeoutMs":300}"""));
        Assert.Equal((UixErrorCodes.NotActionable, "notEnabled"), (disabled.Code, disabled.Data?.GetProperty("reason").GetString()));
        var readOnly = Error(await RawAsync(pipe, UixMethods.ActionType, $$"""{"selector":"{{Escape(Selector("input[attr.id=\"ro\"]"))}}","text":"x","timeoutMs":300}"""));
        Assert.Equal((UixErrorCodes.NotActionable, "notEditable"), (readOnly.Code, readOnly.Data?.GetProperty("reason").GetString()));
        Assert.Empty(_web.Browser.ActionMethods);
    }

    [Fact]
    public async Task Secret_fields_need_allowSensitiveInput_and_the_text_never_leaves_the_page()
    {
        var pipe = Start(Allow());
        foreach (var field in new[] { "pw", "otp" })
        {
            var raw = await RawAsync(pipe, UixMethods.ActionType, $$"""{"selector":"{{Escape(Selector($"input[attr.id=\"{field}\"]"))}}","text":"{{Secret}}"}""");
            var (code, _, data) = Error(raw);
            Assert.Equal((UixErrorCodes.ActionDenied, "sensitiveTarget"), (code, data?.GetProperty("reason").GetString()));
            Assert.DoesNotContain(Secret, raw, StringComparison.Ordinal);
        }

        Assert.Empty(_web.Browser.ActionMethods);

        var allowed = Start(Allow(p => p with { AllowSensitiveInput = true, Audit = p.Audit with { LogText = true } }));
        var answer = await RawAsync(allowed, UixMethods.ActionType, $$"""{"selector":"{{Escape(Selector("input[attr.id=\"pw\"]"))}}","text":"{{Secret}}"}""");
        Assert.Contains("\"executed\":true", answer, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, answer, StringComparison.Ordinal);
        Assert.DoesNotContain("\"verified\"", answer, StringComparison.Ordinal); // a secret is never read back
        Assert.Equal(Secret, FakeActionPage.ById(_web, "pw").InputValue);
        Assert.DoesNotContain(Secret, AuditText, StringComparison.Ordinal); // not even with audit.logText (sensitive target)
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Allowed_origins_cover_the_page_and_the_frame_document()
    {
        var pipe = Start(Allow(p => p with { AllowedOrigins = ["http://localhost/"] }));
        var main = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.id=\"go\"]") });
        Assert.True(main.Executed);

        // The out-of-process iframe comes from 127.0.0.1: outside the allowed origins although the page is inside.
        var raw = await RawAsync(pipe, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[attr.id=\"oop-btn\"]"))}}"}""");
        var (code, message, data) = Error(raw);
        Assert.Equal((UixErrorCodes.ActionDenied, "originNotAllowed"), (code, data?.GetProperty("reason").GetString()));
        Assert.Contains(FakeActionPage.FrameUrl, message, StringComparison.Ordinal);
        Assert.DoesNotContain(_web.Browser.Events, e => e.TargetId == "OOP1");
    }

    [Fact]
    public async Task Policy_techs_and_modes_apply_to_cdp()
    {
        var uiaOnly = Start(Allow(p => p with { Techs = ["uia"] }));
        var tech = Error(await RawAsync(uiaOnly, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[attr.id=\"go\"]"))}}"}"""));
        Assert.Equal((UixErrorCodes.ActionDenied, "techNotAllowed"), (tech.Code, tech.Data?.GetProperty("reason").GetString()));

        var hardwareOnly = Start(Allow(p => p with { AllowSemantic = false, AllowHardware = true }));
        var dry = await InvokeAsync(hardwareOnly, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[attr.id=\"go\"]"), DryRun = true });
        Assert.Equal((Protocol.Dtos.ActionMode.Hardware, "sendInput.click"), (dry.Mode, dry.Method));
        Assert.Empty(_web.Browser.ActionMethods);
    }

    /// <summary>The browser process (pid 77) and the client, both medium integrity.</summary>
    private sealed class BrowserPlatform : IActionPlatform
    {
        private readonly ConcurrentDictionary<int, ProcessFacts> _processes = new()
        {
            [FakeWeb.ProcessId] = new ProcessFacts(FakeWeb.ProcessId, "msedge.exe", @"C:\Program Files\Edge\msedge.exe", 0x2000),
            [777] = new ProcessFacts(777, "client.exe", @"C:\Tools\client.exe", 0x2000),
        };

        public int DaemonIntegrity => 0x2000;

        public NodeBounds VirtualScreen => new(0, 0, 1920, 1080);

        public ProcessFacts? DescribeProcess(int processId) => _processes.GetValueOrDefault(processId);

        public int? ClientProcessId(Stream connection) => 777;

        public int ProcessOfWindow(long windowHandle) => windowHandle == FakeWeb.Window ? FakeWeb.ProcessId : 0;
    }

    private sealed class CdpExecutors(CdpActionExecutor cdp) : IActionExecutors
    {
        public IActionExecutor? Semantic(string tech) => tech == CdpDriver.TechName ? cdp : null;

        public IActionExecutor? Hardware => null;
    }
}
