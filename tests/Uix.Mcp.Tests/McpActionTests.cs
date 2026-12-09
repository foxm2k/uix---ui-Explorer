using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>
/// AK-MC1 (SPEC-PHASE4 §9, invariant 21): the action tools exist only with <c>--allow-actions --allow-process …</c>, send the MCP
/// allowlist as <c>processScope</c> (the daemon acts on the intersection only), a read-only daemon gives <c>isError</c> with the
/// start command, and typed text never appears in results, logs or the audit (AK-G3). Against a real daemon RPC host with the
/// action pipeline and a fake driver (<see cref="ActionHarness"/>, private pipe); the real <c>uix.exe mcp</c> over stdio at the end.
/// </summary>
public sealed class McpActionTests
{
    private const string Secret = "S3cr3t-Mcp-Pa55";
    private const string Button = "window >> button[name=\"Element 1\"]";

    private static readonly string[] ActionTools = ["uix_click", "uix_focus", "uix_invoke", "uix_select", "uix_send_keys", "uix_type"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task With_the_flag_the_six_action_tools_follow_the_unchanged_read_tools()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);
        var response = await mcp.Client.RequestAsync("tools/list", new JsonObject(), ct: Ct);
        var tools = response.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(20, tools.Length);

        // The first 14 are byte-identical to the read-only list of Phase 5 (12 of Phase 3, then the page tools of S26, D12), the
        // action tools come after them.
        var phase5 = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Root, "tests", "Uix.Mcp.Tests", "Snapshots", "tools-list.phase5.json")))
            .RootElement.GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(14, phase5.Length);
        Assert.Equal(phase5.Select(t => t.GetRawText()), tools.Take(14).Select(t => t.GetRawText()));
        Assert.Equal(ActionTools, tools.Skip(14).Select(t => t.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        foreach (var tool in tools.Skip(14))
        {
            var annotations = tool.GetProperty("annotations");
            Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean());
            Assert.True(annotations.GetProperty("destructiveHint").GetBoolean());
            Assert.False(annotations.GetProperty("idempotentHint").GetBoolean());
            Assert.True(annotations.GetProperty("openWorldHint").GetBoolean());
            var properties = tool.GetProperty("inputSchema").GetProperty("properties");
            Assert.False(properties.TryGetProperty("processScope", out _), $"{tool.GetProperty("name")} must not offer processScope");
            Assert.Contains("fake.exe", tool.GetProperty("description").GetString(), StringComparison.Ordinal);
        }

        var instructions = mcp.InitializeResult.GetProperty("instructions").GetString()!;
        Assert.True(instructions.Length < 4096, $"instructions have {instructions.Length} characters");
        Assert.Contains("Actions (enabled by the user for: fake.exe)", instructions, StringComparison.Ordinal);
        Assert.Contains("uix daemon --allow-actions", instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("It is read-only: it never clicks", instructions, StringComparison.Ordinal);
        Assert.Contains("action tools ENABLED for fake.exe", mcp.LogText, StringComparison.Ordinal);
        Assert.Empty(mcp.Client.WireViolations);
    }

    [Fact]
    public void Instructions_with_a_long_allowlist_stay_below_4096_characters()
    {
        var eight = Enumerable.Range(1, 8).Select(i => $@"C:\Program Files\Vendor {i}\Some Application {i}\application{i}.exe").ToArray();
        var text = McpHost.ActionInstructions(eight);
        Assert.True(text.Length < 4096, $"{text.Length} characters");
        Assert.Contains(eight[^1], text, StringComparison.Ordinal); // all fit: none cut

        // Review finding (S22): 40 long paths would exceed the limit – the list is cut with "… and N more".
        var many = Enumerable.Range(1, 40).Select(i => $@"C:\Program Files\Vendor {i}\Some Application {i}\application{i}.exe").ToArray();
        var cut = McpHost.ActionInstructions(many);
        Assert.True(cut.Length < 4096, $"{cut.Length} characters");
        Assert.Contains(many[0], cut, StringComparison.Ordinal);
        Assert.Matches(@" … and \d+ more\): uix_click", cut);
        Assert.DoesNotContain(many[^1], cut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Actions_run_within_the_mcp_allowlist_and_report_one_line()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe", "other.exe"));
        daemon.Driver.Configure(daemon.Node("e:103"), s => s.Editable = true);
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);

        var click = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button }, ct: Ct);
        Assert.False(click.IsError, click.Text);
        Assert.StartsWith("Clicked e:101 button \"Element 1\" (fake.exe pid=4242): semantic, ", click.Text);
        Assert.DoesNotContain('\n', click.Text);
        Assert.True(click.Structured!.Value.GetProperty("executed").GetBoolean());
        Assert.Single(daemon.Driver.Executed);

        var dry = await mcp.Client.CallToolAsync("uix_invoke", new JsonObject { ["elementId"] = "e:102", ["dryRun"] = true }, ct: Ct);
        Assert.False(dry.IsError, dry.Text);
        Assert.StartsWith("Dry run, nothing done: invoke e:102 button \"Element 2\"", dry.Text);
        Assert.Contains("policy: allowed", dry.Text, StringComparison.Ordinal);
        Assert.Single(daemon.Driver.Executed);

        var type = await mcp.Client.CallToolAsync("uix_type", new JsonObject { ["elementId"] = "e:103", ["text"] = Secret }, ct: Ct);
        Assert.False(type.IsError, type.Text);
        Assert.StartsWith($"Typed {Secret.Length} chars into e:103", type.Text);
        Assert.Equal(Secret, daemon.Driver.Executed.Last().Request.Text);
        AssertNoSecret(mcp, daemon, type);
    }

    [Fact]
    public async Task A_process_outside_the_mcp_allowlist_is_denied_by_the_daemon_even_if_the_daemon_allows_it()
    {
        // The daemon allows fake.exe, this MCP server only other.exe: the intersection is empty for the fake app.
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe", "other.exe"));
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["other.exe"]);

        var denied = await mcp.Client.CallToolAsync("uix_type", new JsonObject { ["selector"] = Button, ["text"] = Secret }, ct: Ct);
        Assert.True(denied.IsError);
        Assert.StartsWith("ActionDenied (notAllowlisted, fake.exe", denied.Text);
        Assert.Contains("acts only on other.exe", denied.Text, StringComparison.Ordinal);
        Assert.Empty(daemon.Driver.Executed);
        AssertNoSecret(mcp, daemon, denied);

        // A dry run names the same rule as the policy.
        var dry = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button, ["dryRun"] = true }, ct: Ct);
        Assert.False(dry.IsError, dry.Text);
        Assert.Contains("policy: notAllowlisted", dry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agent_cannot_set_processScope_itself()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["other.exe"]);
        var result = await mcp.Client.CallToolAsync("uix_click",
            new JsonObject { ["selector"] = Button, ["processScope"] = new JsonArray("fake.exe") }, ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("processScope is set by uix mcp itself", result.Text, StringComparison.Ordinal);
        Assert.Empty(daemon.Driver.Executed);

        var both = await mcp.Client.CallToolAsync("uix_focus", new JsonObject { ["selector"] = Button, ["elementId"] = "e:101" }, ct: Ct);
        Assert.True(both.IsError);
        Assert.Contains("exactly one of elementId or selector", both.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_only_daemon_gives_isError_with_the_start_command_and_dry_runs_still_work()
    {
        await using var daemon = new ActionHarness(ActionPolicy.Disabled);
        daemon.Driver.Configure(daemon.Node("e:103"), s => s.Editable = true);
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);

        var click = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button }, ct: Ct);
        Assert.True(click.IsError);
        Assert.StartsWith("ActionsDisabled", click.Text);
        Assert.Contains("Ask the user to restart it with actions enabled: uix daemon --allow-actions --allow-process <app.exe> --replace", click.Text, StringComparison.Ordinal);

        var dry = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button, ["dryRun"] = true }, ct: Ct);
        Assert.False(dry.IsError, dry.Text);
        Assert.Contains("policy: actionsDisabled – the real action would be refused", dry.Text, StringComparison.Ordinal);
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task Not_actionable_errors_name_the_reason_and_the_matches()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Elements.ChildCount = 3;
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);

        var ambiguous = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = "window >> button", ["timeoutMs"] = 2000 }, ct: Ct);
        Assert.True(ambiguous.IsError);
        Assert.StartsWith("NotActionable (ambiguous, 3 matches", ambiguous.Text);
        Assert.Contains("make the selector unique", ambiguous.Text, StringComparison.Ordinal);
        Assert.Contains("\ne:100 button \"Element 0\"", ambiguous.Text, StringComparison.Ordinal);

        var missing = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = "window >> button[name=\"Nope\"]", ["timeoutMs"] = 0 }, ct: Ct);
        Assert.True(missing.IsError);
        Assert.StartsWith("NotActionable (notFound, 0 matches", missing.Text);

        var range = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button, ["timeoutMs"] = 70000 }, ct: Ct);
        Assert.True(range.IsError);
        Assert.Contains("timeoutMs must be between 0 and 60000", range.Text, StringComparison.Ordinal);
        Assert.Empty(daemon.Driver.Executed);
    }

    [Fact]
    public async Task A_sensitive_target_is_refused_and_the_secret_stays_redacted()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Driver.Configure(daemon.Node("e:104"), s => { s.Sensitive = true; s.Editable = true; });
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);

        var result = await mcp.Client.CallToolAsync("uix_type", new JsonObject { ["elementId"] = "e:104", ["text"] = Secret }, ct: Ct);
        Assert.True(result.IsError);
        Assert.StartsWith("ActionDenied (sensitiveTarget", result.Text);
        Assert.Empty(daemon.Driver.Executed);
        AssertNoSecret(mcp, daemon, result);
    }

    [Fact]
    public async Task A_command_field_is_refused_with_the_policy_hint()
    {
        // S30b: SAP's OK-code field (driver-neutral: IsCommandField) needs actions.sap.allowOkCode.
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe"));
        daemon.Driver.Configure(daemon.Node("e:104"), s => { s.CommandField = true; s.Editable = true; });
        await using var mcp = await InProcessMcp.StartAsync(daemon.Pipe, Ct, actions: ["fake.exe"]);

        var result = await mcp.Client.CallToolAsync("uix_type", new JsonObject { ["elementId"] = "e:104", ["text"] = Secret }, ct: Ct);
        Assert.True(result.IsError);
        Assert.StartsWith("ActionDenied (okCodeNotAllowed", result.Text);
        Assert.Contains("actions.sap.allowOkCode", result.Text, StringComparison.Ordinal);
        Assert.Empty(daemon.Driver.Executed);
        AssertNoSecret(mcp, daemon, result);
    }

    // ----- the real uix.exe mcp over stdio (AK-MC1) -----------------------------------------------------------------------

    [Fact]
    public async Task Stdio_allow_actions_without_allow_process_exits_with_2()
    {
        foreach (var arguments in new[] { new[] { "--allow-actions" }, ["--allow-process", "fake.exe"], ["--allow-actions", "--allow-process", "explorer.exe!"] })
        {
            await using var mcp = McpProcess.Start([.. arguments, "--pipe", "uix.test.none"]);
            var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(exit);
            Assert.Equal(2, mcp.ExitCode);
            Assert.Contains("uix mcp: ", mcp.Stderr, StringComparison.Ordinal);
            await mcp.Client.OutputClosed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.Empty(mcp.Client.Lines); // nothing on stdout: no MCP server ran
        }
    }

    [Fact]
    public async Task Stdio_against_a_read_only_daemon_reports_isError_with_the_hint()
    {
        await using var daemon = new ActionHarness(ActionPolicy.Disabled);
        await using var mcp = McpProcess.Start("--pipe", daemon.Pipe, "--allow-actions", "--allow-process", "fake.exe");
        await mcp.Client.InitializeAsync(Ct);
        Assert.Equal(20, (await mcp.Client.ListToolsAsync(Ct)).Length);
        var result = await mcp.Client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Button }, ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("uix daemon --allow-actions", result.Text, StringComparison.Ordinal);
        Assert.Empty(mcp.Client.WireViolations);
    }

    [Fact]
    public async Task Stdio_against_an_enabled_daemon_acts_within_the_intersection_only()
    {
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe", "other.exe"));
        daemon.Driver.Configure(daemon.Node("e:101"), s => s.Editable = true);
        await using (var allowed = McpProcess.Start("--pipe", daemon.Pipe, "--allow-actions", "--allow-process", "FAKE.exe", "--verbose"))
        {
            await allowed.Client.InitializeAsync(Ct);
            var type = await allowed.Client.CallToolAsync("uix_type", new JsonObject { ["selector"] = Button, ["text"] = Secret }, ct: Ct);
            Assert.False(type.IsError, type.Text);
            Assert.Single(daemon.Driver.Executed);
            Assert.Contains("action tools ENABLED for FAKE.exe", allowed.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain(allowed.Client.Lines.Concat([allowed.Stderr]), line => line.Contains(Secret, StringComparison.Ordinal));
        }

        await using var other = McpProcess.Start("--pipe", daemon.Pipe, "--allow-actions", "--allow-process", "other.exe", "--verbose");
        await other.Client.InitializeAsync(Ct);
        var denied = await other.Client.CallToolAsync("uix_type", new JsonObject { ["selector"] = Button, ["text"] = Secret }, ct: Ct);
        Assert.True(denied.IsError);
        Assert.StartsWith("ActionDenied (notAllowlisted", denied.Text);
        Assert.Single(daemon.Driver.Executed);
        await other.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(other.Client.Lines.Concat([other.Stderr, daemon.AuditText, daemon.DaemonLog]), line => line.Contains(Secret, StringComparison.Ordinal));
        Assert.Empty(other.Client.WireViolations);
    }

    private static void AssertNoSecret(InProcessMcp mcp, ActionHarness daemon, McpToolResult result)
    {
        Assert.DoesNotContain(Secret, result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Structured?.GetRawText() ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(mcp.Client.Lines, line => line.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(Secret, mcp.LogText, StringComparison.Ordinal); // verbose: SDK debug messages included
        Assert.DoesNotContain(Secret, daemon.AuditText + daemon.DaemonLog, StringComparison.Ordinal);
    }
}
