using System.Diagnostics;
using System.Text.Json;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests.Actions;

/// <summary>
/// The action pipeline over a real pipe (S19): default-deny (AK-G1), the guard order of SPEC-PHASE4 §3.4 (AK-G2), redaction
/// (AK-G3) and the waiting behaviour at the RPC edge (AK-W1). The fake executor records what would have been executed.
/// </summary>
public sealed class ActionRpcTests
{
    private const string Secret = "S3cr3t-Pa55w0rd-xyz";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- AK-G1: default-deny ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_only_daemon_refuses_every_real_action_and_has_no_executor()
    {
        await using var daemon = new ActionHarness(ActionPolicy.Disabled);
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionClick, """{"elementId":"e:101"}"""),
                     (UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}"}"""),
                     (UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Ctrl+S"}"""),
                     (UixMethods.ActionInvoke, """{"elementId":"e:101"}"""),
                     (UixMethods.ActionSelect, """{"elementId":"e:101"}"""),
                     (UixMethods.ActionFocus, """{"elementId":"e:101"}"""),
                 })
        {
            var (code, message, data) = Error(await daemon.RawAsync(method, json));
            Assert.Equal(UixErrorCodes.ActionsDisabled, code);
            Assert.Contains("--allow-actions", message);
            Assert.Null(data);
        }

        Assert.Equal(0, daemon.FactoryCalls);
        Assert.False(daemon.Server.Actions.HasExecutors);
        Assert.Empty(daemon.Driver.Executed);
        Assert.Equal(0, daemon.Driver.ReadCount); // refused before resolving anything
        Assert.Equal(6, AuditLines(daemon).Count(l => l.GetProperty("outcome").GetString() == "denied"));
    }

    [Fact]
    public async Task Read_only_daemon_answers_dry_runs_with_the_plan_and_policy_actionsDisabled()
    {
        await using var daemon = new ActionHarness(ActionPolicy.Disabled);
        var result = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:102", DryRun = true });

        Assert.False(result.Executed);
        Assert.True(result.DryRun);
        Assert.Equal("actionsDisabled", result.Policy);
        Assert.Equal(ActionMode.Semantic, result.Mode);
        Assert.Equal("fake.invoke", result.Method);
        Assert.Equal("e:102", result.Target.ElementId);
        Assert.All(result.Checks, c => Assert.True(c.Passed, c.Name));
        Assert.Contains(result.Checks, c => c.Name == "unique");
        Assert.Empty(daemon.Driver.Executed);

        // A read-only daemon plans as if both modes were allowed: a right click shows the hardware path.
        var right = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:102", DryRun = true, Button = MouseButton.Right });
        Assert.Equal(ActionMode.Hardware, right.Mode);
        Assert.Equal("sendInput.click", right.Method);
        Assert.Contains(right.Checks, c => c is { Name: "stable", Passed: true });
    }

    [Fact]
    public async Task Hello_reports_the_policy()
    {
        await using (var readOnly = new ActionHarness(ActionPolicy.Disabled))
        await using (var client = await readOnly.ConnectAsync())
        {
            Assert.False(client.Server.ActionPolicy!.Enabled);
            Assert.Empty(client.Server.ActionPolicy.Processes);
        }

        await using var enabled = new ActionHarness(ActionHarness.Allow("fake.exe", "explorer.exe!") with { AllowHardware = false });
        await using var second = await enabled.ConnectAsync();
        var policy = second.Server.ActionPolicy!;
        Assert.True(policy.Enabled);
        Assert.Equal(["fake.exe", "explorer.exe!"], policy.Processes);
        Assert.Equal(["semantic"], policy.Modes);
        Assert.Equal("deny", policy.SensitiveInput);
        Assert.Equal(1, enabled.FactoryCalls);
        Assert.Contains("actions ENABLED for fake.exe, explorer.exe!; modes semantic", enabled.DaemonLog);
    }

    [Fact]
    public async Task Enabled_daemon_executes_exactly_once_on_the_resolved_target()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        var result = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { Selector = "window >> button[aid=\"el3\"]" });

        Assert.True(result.Executed);
        Assert.False(result.DryRun);
        Assert.Null(result.Policy);
        Assert.Equal("fake.invoke", result.Method);
        Assert.Equal("e:103", result.Target.ElementId);
        var executed = Assert.Single(daemon.Driver.Executed);
        Assert.Equal("fake.invoke", executed.Plan.Method);
        var audit = Assert.Single(AuditLines(daemon));
        Assert.Equal("executed", audit.GetProperty("outcome").GetString());
        Assert.Equal("action-test", audit.GetProperty("client").GetString());
        Assert.Equal(FakeActionPlatform.ClientPid, audit.GetProperty("clientPid").GetInt32());
        Assert.Equal("fake.exe", audit.GetProperty("target").GetProperty("process").GetString());
    }

    /// <summary>
    /// NFR SPEC-PHASE4 §13: the overhead of an action without waiting (guard, planning, flash request, audit, RPC round trip)
    /// stays at most 30 ms (p95 over a warm connection; the fake executor returns at once).
    /// </summary>
    [Fact]
    [Trait("Category", "Performance")]
    public async Task NFR_the_overhead_of_an_action_without_waiting_is_at_most_30_ms()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        await using var client = await daemon.ConnectAsync();
        var samples = new List<double>();
        for (var i = 0; i < 45; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { ElementId = "e:101", TimeoutMs = 0 }, Ct);
            stopwatch.Stop();
            Assert.True(result.Executed);
            if (i >= 5)
            {
                samples.Add(stopwatch.Elapsed.TotalMilliseconds); // the first calls warm up JIT and the audit file
            }
        }

        samples.Sort();
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        Assert.True(p95 <= 30, $"action overhead p95 {p95:0.0} ms (median {samples[samples.Count / 2]:0.0} ms)");
        Assert.Equal(45, daemon.Driver.Executed.Count);
    }

    [Fact]
    public async Task A_call_that_does_not_return_in_time_is_dispatched_with_TargetBusy()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Driver.Execution = new Core.Actions.ActionExecution(Dispatched: true);
        var result = await daemon.InvokeAsync(UixMethods.ActionInvoke, new InvokeParams { ElementId = "e:101" });
        Assert.True(result.Executed);
        Assert.True(result.Dispatched);
        Assert.Equal(["TargetBusy"], result.Warnings);
        Assert.Equal("dispatched", Assert.Single(AuditLines(daemon)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Blocking_semantic_paths_are_avoided_by_auto_and_flagged_in_dry_runs()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Driver.Configure(daemon.Node("e:101"), s => s.SemanticMayBlock = true);

        var auto = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", DryRun = true });
        Assert.Equal(ActionMode.Hardware, auto.Mode);
        Assert.Empty(auto.Warnings);

        var semantic = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", DryRun = true, Mode = ActionMode.Semantic });
        Assert.Equal("fake.invoke", semantic.Method);
        Assert.Equal(["TargetMayBlock"], semantic.Warnings);

        // Hardware not allowed: auto keeps the blocking semantic path instead of failing (SPEC-PHASE4 §5.8).
        await using var semanticOnly = new ActionHarness(ActionHarness.Allow("fake.exe") with { AllowHardware = false });
        semanticOnly.Driver.Configure(semanticOnly.Node("e:101"), s => s.SemanticMayBlock = true);
        var fallback = await semanticOnly.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", DryRun = true });
        Assert.Equal(ActionMode.Semantic, fallback.Mode);
        Assert.Equal(["TargetMayBlock"], fallback.Warnings);
    }

    // ---- AK-G2: guard order (SPEC-PHASE4 §3.4)--------------------------------------------------------------------------

    [Fact]
    public async Task Target_outside_the_allowlist_is_denied_and_dry_run_reports_it()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("other.exe"));
        var (code, message, data) = Error(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}"""));
        Assert.Equal(UixErrorCodes.ActionDenied, code);
        Assert.Equal("notAllowlisted", data!.Value.GetProperty("reason").GetString());
        Assert.Equal("fake.exe", data.Value.GetProperty("process").GetString());
        Assert.Contains("other.exe", message);

        var dry = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", DryRun = true });
        Assert.Equal("notAllowlisted", dry.Policy);
        Assert.False(dry.Executed);
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task ProcessScope_only_narrows()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        Assert.Equal("notAllowlisted", Reason(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101","processScope":["other.exe"]}""")));
        var inScope = await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", ProcessScope = ["FAKE.EXE"] });
        Assert.True(inScope.Executed);

        await using var narrow = new ActionHarness(ActionHarness.Allow("other.exe"));
        Assert.Equal("notAllowlisted", Reason(await narrow.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101","processScope":["fake.exe"]}""")));

        var (code, message, _) = Error(await narrow.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101","processScope":["fake.exe!"]}"""));
        Assert.Equal(UixErrorCodes.InvalidParams, code);
        Assert.Contains("only allowed in the daemon's allowlist", message);
        Assert.Single(daemon.Driver.Executed);
    }

    [Fact]
    public async Task Blocked_processes_stay_blocked_even_on_the_allowlist()
    {
        await using var uix = new ActionHarness(ActionHarness.Allow("uix.exe"), p => p.SetApp("uix.exe"));
        Assert.Equal("protectedProcess", Reason(await uix.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));

        // The element's own process counts as well (SPEC-PHASE4 §3.5), even when the window's process is allowed.
        await using var consent = new ActionHarness(ActionHarness.Allow("fake.exe", "consent.exe"));
        consent.Platform.Processes[99] = new ProcessFacts(99, "consent.exe", @"C:\Windows\System32\consent.exe", FakeActionPlatform.Medium);
        consent.Driver.Configure(consent.Node("e:101"), s => s.ProcessId = 99);
        Assert.Equal("protectedProcess", Reason(await consent.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));

        // Blocked decides before the allowlist: not "notAllowlisted".
        await using var logon = new ActionHarness(ActionHarness.Allow("other.exe"), p => p.SetApp("LogonUI.exe"));
        Assert.Equal("protectedProcess", Reason(await logon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));
    }

    [Fact]
    public async Task WebView2_of_the_inspector_is_blocked_but_other_webview_hosts_are_not()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("msedgewebview2.exe"), p =>
        {
            p.Processes[50] = new ProcessFacts(50, "Uix.Inspector.exe", @"C:\Uix\Uix.Inspector.exe", FakeActionPlatform.Medium);
            p.Processes[60] = new ProcessFacts(60, "msedgewebview2.exe", @"C:\WebView\msedgewebview2.exe", FakeActionPlatform.Medium, ParentProcessId: 50);
            p.SetApp("msedgewebview2.exe", parent: 60);
        });
        Assert.Equal("protectedProcess", Reason(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));

        daemon.Platform.Processes[50] = daemon.Platform.Processes[50] with { ImageName = "ms-teams.exe" };
        Assert.True((await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101" })).Executed);
    }

    [Fact]
    public async Task Guarded_processes_need_the_confirmation_mark()
    {
        await using var plain = new ActionHarness(ActionHarness.Allow("explorer.exe"), p => p.SetApp("explorer.exe"));
        var (_, message, data) = Error(await plain.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}"""));
        Assert.Equal("protectedProcess", data!.Value.GetProperty("reason").GetString());
        Assert.Contains("'explorer.exe!'", message);

        await using var confirmed = new ActionHarness(ActionHarness.Allow("Explorer.EXE!"), p => p.SetApp("explorer.exe"));
        Assert.True((await confirmed.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", ProcessScope = ["explorer.exe"] })).Executed);
    }

    [Fact]
    public async Task Uwp_targets_are_decided_by_the_app_not_the_frame_host()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("CalculatorApp.exe"), p =>
        {
            p.Processes[70] = new ProcessFacts(70, "ApplicationFrameHost.exe", @"C:\Windows\System32\ApplicationFrameHost.exe", FakeActionPlatform.Medium);
            p.Windows[0x2000] = 70;
            p.SetApp("CalculatorApp.exe");
        });
        daemon.Driver.Configure(daemon.Node("e:101"), s => s.TopLevelWindow = 0x2000);
        Assert.True((await daemon.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101" })).Executed);
    }

    [Fact]
    public async Task Client_integrity_is_checked_before_the_target_is_resolved()
    {
        // A selector that matches nothing: the client check (step 2) answers before the waiting (step 3) starts.
        const string json = """{"selector":"window >> button[name=\"Nope\"]","timeoutMs":5000}""";
        await using (var low = new ActionHarness(ActionHarness.Allow("fake.exe"), p => p.SetClient(FakeActionPlatform.Low)))
        {
            var watch = Stopwatch.StartNew();
            Assert.Equal("clientIntegrity", Reason(await low.RawAsync(UixMethods.ActionClick, json)));
            Assert.True(watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
            Assert.Equal(0, low.Driver.ReadCount);
        }

        await using (var container = new ActionHarness(ActionHarness.Allow("fake.exe"), p => p.SetClient(FakeActionPlatform.Medium, appContainer: true)))
        {
            Assert.Equal("clientIntegrity", Reason(await container.RawAsync(UixMethods.ActionClick, json)));
        }

        await using (var unknown = new ActionHarness(ActionHarness.Allow("fake.exe"), p => p.Client = null))
        {
            Assert.Equal("clientIntegrity", Reason(await unknown.RawAsync(UixMethods.ActionClick, json)));
        }

        await using var high = new ActionHarness(ActionHarness.Allow("fake.exe"), p => p.SetClient(FakeActionPlatform.High));
        Assert.True((await high.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101" })).Executed);
    }

    [Fact]
    public async Task Elevated_targets_are_AccessDenied_after_the_allowlist_and_before_the_tech()
    {
        await using var elevated = new ActionHarness(ActionHarness.Allow("fake.exe") with { Techs = ["cdp"] }, p => p.SetApp("fake.exe", FakeActionPlatform.High));
        var (code, message, data) = Error(await elevated.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}"""));
        Assert.Equal(UixErrorCodes.AccessDenied, code);
        Assert.Equal("accessDenied", data!.Value.GetProperty("reason").GetString());
        Assert.Contains("UIPI", message);

        var dry = await elevated.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101", DryRun = true });
        Assert.Equal("accessDenied", dry.Policy);

        // Not on the allowlist wins over the integrity level.
        await using var notListed = new ActionHarness(ActionHarness.Allow("other.exe"), p => p.SetApp("fake.exe", FakeActionPlatform.High));
        Assert.Equal("notAllowlisted", Reason(await notListed.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));

        // min(client, daemon): a medium client cannot reach a medium target through a high daemon... but neither above itself.
        await using var lowClient = new ActionHarness(ActionHarness.Allow("fake.exe"), p =>
        {
            p.DaemonIntegrity = FakeActionPlatform.Low;
            p.SetClient(FakeActionPlatform.Low);
        });
        Assert.Equal("accessDenied", Reason(await lowClient.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));
    }

    [Fact]
    public async Task Tech_mode_sensitive_and_chord_rules_are_enforced()
    {
        await using var tech = new ActionHarness(ActionHarness.Allow("fake.exe") with { Techs = ["cdp"] });
        Assert.Equal("techNotAllowed", Reason(await tech.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));

        await using var semanticOnly = new ActionHarness(ActionHarness.Allow("fake.exe") with { AllowHardware = false });
        var (_, message, data) = Error(await semanticOnly.RawAsync(UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Ctrl+S"}"""));
        Assert.Equal("modeNotAllowed", data!.Value.GetProperty("reason").GetString());
        Assert.Contains("hardware", message);
        Assert.True((await semanticOnly.InvokeAsync(UixMethods.ActionClick, new ClickParams { ElementId = "e:101" })).Executed);

        await using var chords = new ActionHarness(ActionHarness.Allow("fake.exe"));
        foreach (var blocked in new[] { "Alt+Tab", "Ctrl+Esc", "Ctrl+Alt+Delete", "Ctrl+Shift+Esc", "Alt+Esc" })
        {
            Assert.Equal("blockedChord", Reason(await chords.RawAsync(UixMethods.ActionSendKeys, $$"""{"selector":"window >> button[name=\"Nope\"]","keys":"{{blocked}}"}""")));
        }

        Assert.Equal(0, chords.Driver.ReadCount); // static, before any waiting

        // Win is not even a key (syntax error with a position).
        var (code, winMessage, winData) = Error(await chords.RawAsync(UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Win+R"}"""));
        Assert.Equal(UixErrorCodes.InvalidParams, code);
        Assert.Contains("Win", winMessage);
        Assert.Equal(0, winData!.Value.GetProperty("start").GetInt32());
    }

    [Fact]
    public async Task Dry_runs_report_the_reason_of_the_real_run_when_several_rules_are_violated()
    {
        // Chord (9, before resolving) beats the allowlist (5).
        await using var other = new ActionHarness(ActionHarness.Allow("other.exe"));
        Assert.Equal("blockedChord", Reason(await other.RawAsync(UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Alt+Tab"}""")));
        Assert.Contains("\"policy\":\"blockedChord\"", await other.RawAsync(UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Alt+Tab","dryRun":true}"""));

        // The mode (7) beats the secret (8).
        await using var semanticOnly = new ActionHarness(ActionHarness.Allow("fake.exe") with { AllowHardware = false });
        semanticOnly.Driver.Configure(semanticOnly.Node("e:101"), s => (s.Editable, s.Sensitive) = (true, true));
        const string hardwareType = """{"elementId":"e:101","text":"x","mode":"hardware"}""";
        Assert.Equal("modeNotAllowed", Reason(await semanticOnly.RawAsync(UixMethods.ActionType, hardwareType)));
        Assert.Contains("\"policy\":\"modeNotAllowed\"", await semanticOnly.RawAsync(UixMethods.ActionType, hardwareType.Replace("}", ",\"dryRun\":true}", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_client_whose_appcontainer_state_is_unknown_is_refused()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Platform.Processes[FakeActionPlatform.ClientPid] = daemon.Platform.Processes[FakeActionPlatform.ClientPid] with { IsAppContainer = null };
        Assert.Equal("clientIntegrity", Reason(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}""")));
    }

    [Fact]
    public async Task A_single_match_next_to_a_skipped_part_is_not_unique()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Elements.Unresponsive = node => node.Role == "window";
        var (code, message, _) = Error(await daemon.RawAsync(UixMethods.ActionClick, """{"selector":"window >> button[name=\"Element 1\"]","timeoutMs":200}"""));
        Assert.Equal(UixErrorCodes.Timeout, code);
        Assert.Contains("unique", message);
        Assert.Empty(daemon.Driver.Executed);
        Assert.Equal("notActionable", Assert.Single(AuditLines(daemon)).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Invalid_parameters_are_rejected_before_anything_else()
    {
        await using var daemon = new ActionHarness(ActionPolicy.Disabled);
        foreach (var (method, json, expected) in new[]
                 {
                     (UixMethods.ActionClick, "{}", "exactly one"),
                     (UixMethods.ActionClick, """{"elementId":"e:101","selector":"window"}""", "exactly one"),
                     (UixMethods.ActionClick, """{"elementId":"e:101","clickCount":3}""", "clickCount"),
                     (UixMethods.ActionClick, """{"elementId":"e:101","modifiers":["win"]}""", "modifier"),
                     (UixMethods.ActionClick, """{"elementId":"e:101","timeoutMs":60001}""", "timeoutMs"),
                     (UixMethods.ActionInvoke, """{"elementId":"e:101","mode":"hardware"}""", "always semantic"),
                     (UixMethods.ActionFocus, """{"elementId":"e:101","mode":"hardware"}""", "always semantic"),
                     (UixMethods.ActionSelect, """{"elementId":"e:101","itemText":"A","itemNth":2}""", "at most one"),
                     (UixMethods.ActionSelect, """{"elementId":"e:101","itemNth":0}""", "itemNth"),
                     (UixMethods.ActionType, """{"elementId":"e:101","text":""}""", "1 to"),
                     (UixMethods.ActionSendKeys, """{"elementId":"e:101","keys":"Ctrl+"}""", "keys"),
                 })
        {
            var (code, message, _) = Error(await daemon.RawAsync(method, json));
            Assert.True(code == UixErrorCodes.InvalidParams, $"{method} {json}: {code} {message}");
            Assert.Contains(expected, message, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- AK-G3: redaction -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Secret_typed_into_a_denied_sensitive_target_appears_nowhere()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Driver.Configure(daemon.Node("e:101"), s => (s.Editable, s.Sensitive) = (true, true));

        var raw = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}"}""");
        Assert.Equal("sensitiveTarget", Reason(raw));
        var dry = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}","dryRun":true}""");
        Assert.Contains("\"policy\":\"sensitiveTarget\"", dry);

        // The caller's own mark counts as sensitive too.
        Assert.Equal("sensitiveTarget", Reason(await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:102","text":"{{Secret}}","sensitive":true}""")));

        AssertNowhere(daemon, raw, dry);
        Assert.Contains($"<redacted {Secret.Length} chars>", daemon.AuditText);
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task Secret_typed_into_an_allowed_sensitive_target_stays_redacted_even_with_logText()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe") with { AllowSensitiveInput = true, Audit = new ActionAuditOptions(LogText: true) });
        daemon.Driver.Configure(daemon.Node("e:101"), s => (s.Editable, s.Sensitive) = (true, true));

        var raw = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}"}""");
        Assert.Contains("\"executed\":true", raw);
        Assert.DoesNotContain("\"verified\"", raw); // never re-read a secret field
        AssertNowhere(daemon, raw);
        Assert.Contains($"<redacted {Secret.Length} chars>", daemon.AuditText);
        Assert.Equal(Secret, Assert.Single(daemon.Driver.Executed).Request.Text); // only the executor sees it
    }

    [Fact]
    public async Task LogText_never_writes_a_secret_when_the_call_ends_before_the_dispatch()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe") with { AllowSensitiveInput = true, Audit = new ActionAuditOptions(LogText: true) });
        daemon.Driver.Configure(daemon.Node("e:101"), s => (s.Editable, s.Sensitive, s.Enabled) = (true, true, false));
        Assert.Equal(UixErrorCodes.NotActionable, Error(await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}","timeoutMs":0}""")).Code);

        await using var denied = new ActionHarness(ActionHarness.Allow("fake.exe") with { Audit = new ActionAuditOptions(LogText: true) });
        denied.Driver.Configure(denied.Node("e:101"), s => (s.Editable, s.Sensitive) = (true, true));
        var dry = await denied.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}","dryRun":true}""");

        AssertNowhere(daemon);
        AssertNowhere(denied, dry);
        Assert.DoesNotContain(Secret, new TypeParams { ElementId = "e:1", Text = Secret }.ToString(), StringComparison.Ordinal);
        // S27: recorded steps (and everything that prints them) only show the text's length.
        var step = new RecordedStep { Id = 1, Kind = RecordedStepKind.Type, Text = Secret, Warnings = [] };
        Assert.DoesNotContain(Secret, step.ToString(), StringComparison.Ordinal);
        Assert.Contains($"<redacted {Secret.Length} chars>", step.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, new CodeExportParams { Steps = [step], Language = CodeLanguage.Python }.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, new RecorderStopResult { Steps = [step] }.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogText_writes_the_text_only_for_non_sensitive_targets()
    {
        const string plain = "hello audit";
        await using (var logged = new ActionHarness(ActionHarness.Allow("fake.exe") with { Audit = new ActionAuditOptions(LogText: true) }))
        {
            logged.Driver.Configure(logged.Node("e:101"), s => s.Editable = true);
            var raw = await logged.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{plain}}"}""");
            Assert.DoesNotContain(plain, raw);
            Assert.DoesNotContain(plain, logged.DaemonLog);
            Assert.Contains($"\"text\":\"{plain}\"", logged.AuditText);
        }

        await using var redacted = new ActionHarness(ActionHarness.Allow("fake.exe"));
        redacted.Driver.Configure(redacted.Node("e:101"), s => s.Editable = true);
        await redacted.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{plain}}"}""");
        Assert.DoesNotContain(plain, redacted.AuditText);
        Assert.Contains($"<redacted {plain.Length} chars>", redacted.AuditText);
    }

    [Fact]
    public async Task Texts_are_never_echoed_in_errors()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        var tooLong = new string('x', ProtocolLimits.MaxTypeTextLength - Secret.Length + 1) + Secret;
        var invalid = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{tooLong}}"}""");
        Assert.Equal(UixErrorCodes.InvalidParams, Error(invalid).Code);

        // Read-only target (not editable): NotActionable, the message names the check, not the text.
        var notEditable = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:101","text":"{{Secret}}","timeoutMs":0}""");
        Assert.Equal("notEditable", Reason(notEditable));
        var stale = await daemon.RawAsync(UixMethods.ActionType, $$"""{"elementId":"e:999","text":"{{Secret}}"}""");
        Assert.Equal(UixErrorCodes.ElementStale, Error(stale).Code);
        AssertNowhere(daemon, invalid, notEditable, stale);
    }

    // ---- AK-W1 at the RPC edge (the waiter itself: Uix.Core.Tests ActionWaiterTests) ---------------------------------------

    [Fact]
    public async Task Ambiguous_selector_is_NotActionable_with_count_and_matches_and_nothing_runs()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Elements.ChildCount = 7;
        var watch = Stopwatch.StartNew();
        var raw = await daemon.RawAsync(UixMethods.ActionClick, """{"selector":"window >> button","timeoutMs":3000}""");
        watch.Stop();

        var (code, _, data) = Error(raw);
        Assert.Equal(UixErrorCodes.NotActionable, code);
        Assert.Equal("ambiguous", data!.Value.GetProperty("reason").GetString());
        Assert.Equal(7, data.Value.GetProperty("count").GetInt32());
        Assert.Equal(5, data.Value.GetProperty("matches").GetArrayLength());
        Assert.StartsWith("e:", data.Value.GetProperty("matches")[0].GetProperty("elementId").GetString());
        Assert.InRange(watch.ElapsedMilliseconds, 450, 2500);
        Assert.Empty(daemon.Driver.Executed);
        Assert.Equal(0, daemon.Driver.ReadCount);
    }

    [Fact]
    public async Task The_dotnet_client_exposes_the_action_error_data()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Elements.ChildCount = 7;
        await using var client = await daemon.ConnectAsync();

        var ambiguous = await Assert.ThrowsAsync<Uix.Client.UixRpcException>(() =>
            client.ActionClickAsync(new ClickParams { Selector = "window >> button", TimeoutMs = 3000 }, Ct));
        Assert.Equal(UixErrorCodes.NotActionable, ambiguous.Code);
        Assert.Equal("ambiguous", ambiguous.ActionError!.Reason);
        Assert.Equal(7, ambiguous.ActionError.Count);
        Assert.Equal(5, ambiguous.ActionError.Matches!.Count);

        var denied = await Assert.ThrowsAsync<Uix.Client.UixRpcException>(() =>
            client.ActionTypeAsync(new TypeParams { ElementId = "e:101", Text = Secret, ProcessScope = ["other.exe"] }, Ct));
        Assert.Equal(UixErrorCodes.ActionDenied, denied.Code);
        Assert.Equal("notAllowlisted", denied.ActionError!.Reason);
        Assert.DoesNotContain(Secret, denied.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, denied.ErrorData.ToString()!, StringComparison.Ordinal);

        var syntax = await Assert.ThrowsAsync<Uix.Client.UixRpcException>(() =>
            client.ActionClickAsync(new ClickParams { Selector = "window >> button[", TimeoutMs = 0 }, Ct));
        Assert.Equal(UixErrorCodes.SelectorSyntax, syntax.Code);
        Assert.Null(syntax.ActionError);
        Assert.Equal(JsonValueKind.Object, syntax.ErrorData!.Value.ValueKind);
    }

    [Fact]
    public async Task Cancel_request_ends_the_wait_at_once_without_executing()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        await using var client = await daemon.ConnectAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var call = client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = "window >> button[name=\"Nope\"]", TimeoutMs = 30000 }, cts.Token);
        await Task.Delay(300, Ct);
        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");

        var deadline = Stopwatch.StartNew();
        while (!daemon.AuditText.Contains("\"outcome\":\"cancelled\"", StringComparison.Ordinal) && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20, Ct);
        }

        Assert.Contains("\"outcome\":\"cancelled\"", daemon.AuditText);
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task Timeout_zero_checks_once_and_reports_what_was_unmet()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        var notFound = await daemon.RawAsync(UixMethods.ActionClick, """{"selector":"window >> button[name=\"Nope\"]","timeoutMs":0}""");
        Assert.Equal("notFound", Reason(notFound));
        Assert.Equal(0, Error(notFound).Data!.Value.GetProperty("count").GetInt32());

        daemon.Driver.Configure(daemon.Node("e:101"), s => s.Enabled = false);
        var disabled = await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101","timeoutMs":0}""");
        var data = Error(disabled).Data!.Value;
        Assert.Equal("notEnabled", data.GetProperty("reason").GetString());
        Assert.Equal(["enabled"], data.GetProperty("unmet").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(1, daemon.Driver.ReadCount);

        // NotActionable stays an error for dry runs, so scripts see the same behaviour.
        Assert.Equal("notEnabled", Reason(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101","timeoutMs":0,"dryRun":true}""")));
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task Selector_errors_and_stale_ids_keep_their_codes()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        var syntax = Error(await daemon.RawAsync(UixMethods.ActionClick, """{"selector":"button[","timeoutMs":0}"""));
        Assert.Equal(UixErrorCodes.SelectorSyntax, syntax.Code);
        Assert.True(syntax.Data!.Value.TryGetProperty("start", out _));
        Assert.Equal(UixErrorCodes.ElementStale, Error(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:999"}""")).Code);
        Assert.Equal("invalidSelector", Reason(await daemon.RawAsync(UixMethods.ActionClick, """{"selector":"window >> nope::button","timeoutMs":0}""")));
    }

    [Fact]
    public async Task Daemon_without_an_executor_for_the_plan_reports_unsupported()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"), withExecutors: false);
        var (code, message, data) = Error(await daemon.RawAsync(UixMethods.ActionClick, """{"elementId":"e:101"}"""));
        Assert.Equal(UixErrorCodes.NotActionable, code);
        Assert.Equal("unsupported", data!.Value.GetProperty("reason").GetString());
        Assert.Contains("dryRun", message);
    }

    private static void AssertNowhere(ActionHarness daemon, params string[] responses)
    {
        foreach (var response in responses)
        {
            Assert.DoesNotContain(Secret, response);
        }

        Assert.DoesNotContain(Secret, daemon.AuditText);
        Assert.DoesNotContain(Secret, daemon.DaemonLog);
    }

    private static List<JsonElement> AuditLines(ActionHarness daemon) =>
        daemon.AuditText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

    private static string? Reason(string response) =>
        Error(response).Data is { } data && data.TryGetProperty("reason", out var reason) ? reason.GetString() : null;

    private static (int Code, string Message, JsonElement? Data) Error(string response)
    {
        using var doc = JsonDocument.Parse(response);
        Assert.True(doc.RootElement.TryGetProperty("error", out var error), $"expected an error: {response}");
        JsonElement? data = error.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d.Clone() : null;
        return (error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString()!, data);
    }
}
