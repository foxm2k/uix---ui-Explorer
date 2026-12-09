using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Sap.Actions;
using Uix.Driver.Sap.Com;
using Uix.Driver.Sap.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Driver.Sap.Tests;

/// <summary>
/// SAP actions through a real daemon pipe (S30b, SPEC-PHASE6 §11.8, AK-S4): a read-only daemon never calls an action member (dry runs
/// read only), SAP Logon is guarded, the policy's techs apply, the OK-code field needs <c>actions.sap.allowOkCode</c>, a password field
/// needs <c>sensitiveInput: allow</c> and is never read back, and typed text appears in no answer, audit line or log.
/// </summary>
public sealed class SapActionDaemonTests : IAsyncDisposable
{
    private const string Plain = "Klartext-4711-abc";
    private const string Secret = "N3u-Geheim-0815";

    private readonly SapHarness _h = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-sap-action-tests", Guid.NewGuid().ToString("N"));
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

        _h.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Selector(string inner) => $"window[class=\"SAP_FRONTEND_SESSION\"] >> sap::{inner}";

    private static string Escape(string selector) => selector.Replace("\"", "\\\"", StringComparison.Ordinal);

    private static ActionPolicy Allow(Func<ActionPolicy, ActionPolicy>? change = null)
    {
        var policy = new ActionPolicy
        {
            Enabled = true, AllowedProcesses = [ProcessRule.Parse("saplogon.exe!", allowConfirmation: true)], Techs = ["sap"], TechsExplicit = true,
        };
        return change is null ? policy : change(policy);
    }

    /// <summary>A daemon over the fake desktop with the SAP driver and its action pipeline, on a private pipe.</summary>
    private string Start(ActionPolicy policy)
    {
        Directory.CreateDirectory(_directory);
        var probe = new FakeWindowProbe();
        probe.Windows[SapHarness.MainHwnd] = (0, SapHarness.Pid, "SAP_FRONTEND_SESSION");
        var service = new RoutedElementService(
            new FakeInspectionDriver(_h.Host, _h.Desktop), [new SapInspectionDriver(_h.Driver)], new ElementRegistry(), probe, _log);
        var composition = new ActionComposition(
            policy with { Audit = policy.Audit with { Path = AuditPath }, Flash = false },
            new SapPlatform(),
            [new SapActionableDriver(_h.Driver)],
            _ => new SapExecutors(new SapActionExecutor(_h.Driver)));
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var server = new DaemonServer(new DaemonServerOptions(pipe, "9.9.9-test", ["actions", "multitech"]), new FakePickerPlatform(), service, _log, actions: composition);
        _servers.Add((server, server.RunAsync(CancellationToken.None)));
        return pipe;
    }

    private static async Task<ActionResult> InvokeAsync(string pipe, string method, object parameters)
    {
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "sap-action-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
        return await client.InvokeAsync<ActionResult>(method, parameters, Ct);
    }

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

    private static (int Code, string Message, string? Reason) Error(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        var error = document.RootElement.GetProperty("error");
        var reason = error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("reason", out var r)
            ? r.GetString()
            : null;
        return (error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString()!, reason);
    }

    private IReadOnlyList<string> ActionOnlyMembersCalled() =>
        [.. _h.World.Calls.Keys.Where(m => SapMembers.IsAllowed(m, SapMemberUse.Action) && !SapMembers.IsAllowed(m, SapMemberUse.Read))];

    [Fact]
    public async Task Read_only_daemon_never_calls_an_action_member()
    {
        var pipe = Start(ActionPolicy.Disabled);
        var save = Escape(Selector("button[name=\"UIX-SAVE\"]"));
        var user = Escape(Selector("text-field[name=\"UIX-USER\"]"));
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionClick, $$"""{"selector":"{{save}}"}"""),
                     (UixMethods.ActionInvoke, $$"""{"selector":"{{save}}"}"""),
                     (UixMethods.ActionType, $$"""{"selector":"{{user}}","text":"{{Plain}}"}"""),
                     (UixMethods.ActionFocus, $$"""{"selector":"{{user}}"}"""),
                 })
        {
            Assert.Equal(UixErrorCodes.ActionsDisabled, Error(await RawAsync(pipe, method, json)).Code);
        }

        var dry = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[name=\"UIX-SAVE\"]"), DryRun = true });
        Assert.Equal((false, "actionsDisabled", Protocol.Dtos.ActionMode.Semantic, SapActionMethods.Press), (dry.Executed, dry.Policy, dry.Mode, dry.Method));
        var select = await InvokeAsync(pipe, UixMethods.ActionSelect, new SelectParams { Selector = Selector("combo-box"), ItemText = "English", DryRun = true });
        Assert.Equal(SapActionMethods.SetKey, select.Method);

        Assert.True(_h.World.TotalCalls > 0); // SAP was read …
        Assert.Empty(ActionOnlyMembersCalled()); // … but never through an action member
        Assert.Empty(_h.World.Actions);
        Assert.Empty(_h.World.Violations);
        Assert.DoesNotContain(Plain, AuditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Daemon_with_actions_presses_types_selects_and_focuses()
    {
        var pipe = Start(Allow());
        var click = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[name=\"UIX-SAVE\"]") });
        Assert.Equal((true, Protocol.Dtos.ActionMode.Semantic, SapActionMethods.Press), (click.Executed, click.Mode, click.Method));

        var type = await InvokeAsync(pipe, UixMethods.ActionType, new TypeParams { Selector = Selector("text-field[name=\"UIX-USER\"]"), Text = Plain });
        Assert.Equal((true, SapActionMethods.SetText, (bool?)true), (type.Executed, type.Method, type.Verified));

        var select = await InvokeAsync(pipe, UixMethods.ActionSelect, new SelectParams { Selector = Selector("combo-box"), ItemText = "French" });
        Assert.Equal((true, (bool?)true), (select.Executed, select.Verified));

        var focus = await InvokeAsync(pipe, UixMethods.ActionFocus, new FocusParams { Selector = Selector("ctext-field[name=\"UIX-PLANT\"]") });
        Assert.Equal((true, SapActionMethods.SetFocus), (focus.Executed, focus.Method));

        Assert.Equal(
            ["press wnd[0]/usr/btnUIX-SAVE", $"text wnd[0]/usr/txtUIX-USER len={Plain.Length}", "key wnd[0]/usr/cmbUIX-LANG FR", "focus wnd[0]/usr/ctxtUIX-PLANT"],
            _h.World.Actions);
        Assert.Empty(_h.World.Violations);
        Assert.DoesNotContain(Plain, AuditText, StringComparison.Ordinal);
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Plain, StringComparison.Ordinal));
        Assert.Contains("\"tech\":\"sap\"", AuditText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sap_logon_is_guarded_and_the_policy_techs_apply()
    {
        var unconfirmed = Start(Allow(p => p with { AllowedProcesses = [ProcessRule.Parse("saplogon.exe", allowConfirmation: true)] }));
        var guarded = Error(await RawAsync(unconfirmed, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[name=\"UIX-SAVE\"]"))}}"}"""));
        Assert.True((guarded.Code, guarded.Reason) == (UixErrorCodes.ActionDenied, "protectedProcess"), $"{guarded.Code} {guarded.Reason}: {guarded.Message}");
        Assert.Contains("saplogon.exe!", guarded.Message, StringComparison.Ordinal);

        var uiaOnly = Start(Allow(p => p with { Techs = ["uia"] }));
        var tech = Error(await RawAsync(uiaOnly, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[name=\"UIX-SAVE\"]"))}}"}"""));
        Assert.Equal((UixErrorCodes.ActionDenied, "techNotAllowed"), (tech.Code, tech.Reason));
        Assert.Empty(_h.World.Actions);
    }

    [Fact]
    public async Task The_ok_code_field_needs_its_own_policy_flag()
    {
        var pipe = Start(Allow());
        var okcd = Escape(Selector("okcode-field"));
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionType, $$"""{"selector":"{{okcd}}","text":"/nSE16"}"""),
                     (UixMethods.ActionSendKeys, $$"""{"selector":"{{okcd}}","keys":"Enter"}"""),
                 })
        {
            var raw = await RawAsync(pipe, method, json);
            var denied = Error(raw);
            Assert.Equal((UixErrorCodes.ActionDenied, "okCodeNotAllowed"), (denied.Code, denied.Reason));
            Assert.DoesNotContain("SE16", raw, StringComparison.Ordinal);
        }

        // Without the flag nothing may reach the field from elsewhere either: one key per sendKeys, no tabs/line breaks in text.
        var user = Escape(Selector("text-field[name=\"UIX-USER\"]"));
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionSendKeys, $$"""{"selector":"{{user}}","keys":"Tab Enter"}"""),
                     (UixMethods.ActionSendKeys, $$"""{"selector":"{{user}}","keys":"Enter*2"}"""),
                     (UixMethods.ActionType, $$"""{"selector":"{{user}}","text":"a\tb"}"""),
                 })
        {
            var denied = Error(await RawAsync(pipe, method, json));
            Assert.Equal((UixErrorCodes.ActionDenied, "okCodeNotAllowed"), (denied.Code, denied.Reason));
        }

        // A dry run reports the verdict too, focusing the field stays allowed.
        var dry = await InvokeAsync(pipe, UixMethods.ActionType, new TypeParams { Selector = Selector("okcode-field"), Text = "/nSE16", DryRun = true });
        Assert.Equal((false, "okCodeNotAllowed"), (dry.Executed, dry.Policy));
        Assert.True((await InvokeAsync(pipe, UixMethods.ActionFocus, new FocusParams { Selector = Selector("okcode-field") })).Executed);
        Assert.Equal(["focus wnd[0]/tbar[0]/okcd"], _h.World.Actions);

        var allowed = Start(Allow(p => p with { AllowSapOkCode = true }));
        var typed = await InvokeAsync(allowed, UixMethods.ActionType, new TypeParams { Selector = Selector("okcode-field"), Text = "/nSE16" });
        Assert.Equal((true, (bool?)true), (typed.Executed, typed.Verified));
        Assert.Equal("text wnd[0]/tbar[0]/okcd len=6", _h.World.Actions[^1]);
    }

    [Fact]
    public async Task Password_fields_need_allowSensitiveInput_and_are_never_read_back()
    {
        var pipe = Start(Allow());
        var raw = await RawAsync(pipe, UixMethods.ActionType, $$"""{"selector":"{{Escape(Selector("password-field"))}}","text":"{{Secret}}"}""");
        Assert.Equal((UixErrorCodes.ActionDenied, "sensitiveTarget"), (Error(raw).Code, Error(raw).Reason));
        Assert.DoesNotContain(Secret, raw, StringComparison.Ordinal);
        Assert.Empty(_h.World.Actions);

        var allowed = Start(Allow(p => p with { AllowSensitiveInput = true, Audit = p.Audit with { LogText = true } }));
        var answer = await RawAsync(allowed, UixMethods.ActionType, $$"""{"selector":"{{Escape(Selector("password-field"))}}","text":"{{Secret}}"}""");
        Assert.Contains("\"executed\":true", answer, StringComparison.Ordinal);
        Assert.DoesNotContain("\"verified\"", answer, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, answer, StringComparison.Ordinal);
        Assert.Equal([$"text wnd[0]/usr/pwdUIX-PASS len={Secret.Length}"], _h.World.Actions);
        Assert.Empty(_h.World.Violations); // the password's Text was never read
        Assert.DoesNotContain(Secret, AuditText, StringComparison.Ordinal);
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_server_round_trip_is_reported_as_dispatched_with_TargetBusy()
    {
        _h.World.SlowActionMs = 2500;
        var pipe = Start(Allow());
        var result = await InvokeAsync(pipe, UixMethods.ActionClick, new ClickParams { Selector = Selector("button[name=\"UIX-SLOW\"]") });
        Assert.True(result.Executed);
        Assert.Contains(SapActionExecutor.TargetBusy, result.Warnings);
        Assert.Equal(["press wnd[0]/usr/btnUIX-SLOW"], _h.World.Actions);

        // While the session is busy, the next action fails before anything is called (nothing is retried, invariant 17).
        var busy = Error(await RawAsync(pipe, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Selector("button[name=\"UIX-SAVE\"]"))}}","timeoutMs":300}"""));
        Assert.NotEqual(0, busy.Code);
        Assert.Single(_h.World.Actions);
        Assert.Empty(_h.World.Violations);
    }

    /// <summary>The SAP process (saplogon.exe, pid 4711) and the client, both medium integrity.</summary>
    private sealed class SapPlatform : IActionPlatform
    {
        private readonly ConcurrentDictionary<int, ProcessFacts> _processes = new()
        {
            [SapHarness.Pid] = new ProcessFacts(SapHarness.Pid, "saplogon.exe", @"C:\Program Files\SAP\FrontEnd\SAPGUI\saplogon.exe", 0x2000),
            [777] = new ProcessFacts(777, "client.exe", @"C:\Tools\client.exe", 0x2000),
        };

        public int DaemonIntegrity => 0x2000;

        public NodeBounds VirtualScreen => new(0, 0, 1920, 1080);

        public ProcessFacts? DescribeProcess(int processId) => _processes.GetValueOrDefault(processId);

        public int? ClientProcessId(Stream connection) => 777;

        public int ProcessOfWindow(long windowHandle) => windowHandle is SapHarness.MainHwnd or SapHarness.ModalHwnd ? SapHarness.Pid : 0;
    }

    private sealed class SapExecutors(SapActionExecutor sap) : IActionExecutors
    {
        public IActionExecutor? Semantic(string tech) => tech == SapDriver.TechName ? sap : null;

        public IActionExecutor? Hardware => null;
    }
}
