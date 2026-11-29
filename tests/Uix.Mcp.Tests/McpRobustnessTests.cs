using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Client;
using Uix.Tests.Shared;

namespace Uix.Mcp.Tests;

/// <summary>
/// S9 review findings: a daemon that never answers (StreamJsonRpc keeps waiting for a response after a cancellation, the
/// MCP SDK waits for running handlers) must neither hang a call beyond its budget nor keep <c>uix mcp</c> alive after stdin
/// EOF; host-side cancellation and other clients' picker actions are reported clearly.
/// </summary>
public sealed class McpRobustnessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_daemon_that_never_answers_ends_the_call_at_the_budget()
    {
        await using var daemon = new MuteDaemon(answerHello: true);
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct, callBudget: TimeSpan.FromSeconds(1));

        var sw = Stopwatch.StartNew();
        var result = await mcp.Client.CallToolAsync("uix_tree_roots", timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("The Uix daemon did not answer within 1 s", result.Text);
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(3));
        await Wait.UntilAsync(() => daemon.Received.Contains("$/cancelRequest"), because: "the request should be cancelled at the daemon");
    }

    [Fact]
    public async Task A_daemon_that_never_says_hello_ends_the_call_at_the_budget()
    {
        await using var daemon = new MuteDaemon(answerHello: false);
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct, callBudget: TimeSpan.FromSeconds(1));

        var result = await mcp.Client.CallToolAsync("uix_tree_roots", timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("did not answer within 1 s", result.Text);
    }

    [Theory]
    [InlineData(true)] // the call waits for its response
    [InlineData(false)] // the connect waits for system.hello
    public async Task Stdin_eof_ends_the_server_at_once_although_the_daemon_never_answers(bool answerHello)
    {
        await using var daemon = new MuteDaemon(answerHello);
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct);
        await mcp.Client.SendRequestAsync("tools/call", new JsonObject { ["name"] = "uix_tree_roots", ["arguments"] = new JsonObject() }, Ct);
        var waitingFor = answerHello ? "tree.roots" : "system.hello";
        await Wait.UntilAsync(() => daemon.Received.Contains(waitingFor), because: $"the daemon should receive {waitingFor}");

        var sw = Stopwatch.StartNew();
        await mcp.Client.CloseInputAsync();
        Assert.Equal(0, await mcp.Run.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"server needed {sw.ElapsedMilliseconds} ms after EOF");
        Assert.Contains("stopped", mcp.LogText);
    }

    [Fact]
    public async Task Out_of_range_timeouts_are_tool_errors()
    {
        await using var daemon = new TestDaemon();
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct);

        var negative = await mcp.Client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = ">> button", ["timeoutMs"] = -20000 }, ct: Ct);
        Assert.True(negative.IsError);
        Assert.Contains("timeoutMs must be between 1 and 60000 (got -20000)", negative.Text);

        var duration = await mcp.Client.CallToolAsync("uix_highlight", new JsonObject
        {
            ["targets"] = new JsonArray(new JsonObject { ["elementId"] = "e:100" }),
            ["durationMs"] = 0,
        }, ct: Ct);
        Assert.True(duration.IsError);
        Assert.Contains("durationMs must be between 1 and 60000", duration.Text);
    }

    [Fact]
    public async Task A_pick_cancelled_by_the_host_cancels_the_picker_and_the_server_stays_usable()
    {
        await using var daemon = new TestDaemon();
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct);
        var id = await mcp.Client.SendRequestAsync("tools/call", new JsonObject { ["name"] = "uix_pick", ["arguments"] = new JsonObject() }, Ct);
        await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, because: "picker should start");

        await mcp.Client.NotifyAsync("notifications/cancelled", new JsonObject { ["requestId"] = id, ["reason"] = "user aborted" }, Ct);
        await Wait.UntilAsync(() => !daemon.Server.Picker.IsActive && daemon.Platform.Input!.Stopped, because: "the picker should be cancelled");
        Assert.Equal(1, daemon.Server.ConnectedClients); // via picker.cancel, not by dropping the connection

        Assert.False((await mcp.Client.CallToolAsync("uix_tree_roots", ct: Ct)).IsError);
        var again = mcp.Client.CallToolAsync("uix_pick", ct: Ct);
        await Wait.UntilAsync(() => daemon.Server.Picker.IsActive && !daemon.Platform.Input!.Stopped, because: "a new pick should start");
        daemon.Platform.Input!.Escape();
        Assert.Contains("The user cancelled the pick", (await again).Text);
    }

    [Fact]
    public async Task A_picker_of_another_client_gives_PickerBusy_and_its_cancel_is_reported()
    {
        await using var daemon = new TestDaemon();
        await using var mcp = await InProcessMcp.StartAsync(daemon.PipeName, Ct);
        await using var inspector = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "inspector", PipeName = daemon.PipeName, AutoStart = false }, Ct);

        await inspector.PickerStartAsync(Ct);
        var busy = await mcp.Client.CallToolAsync("uix_pick", ct: Ct);
        Assert.True(busy.IsError);
        Assert.StartsWith("PickerBusy: ", busy.Text);
        Assert.Contains("Another client (e.g. the Uix Inspector) is picking", busy.Text);
        await inspector.PickerCancelAsync(Ct);
        await Wait.UntilAsync(() => !daemon.Server.Picker.IsActive);

        var pick = mcp.Client.CallToolAsync("uix_pick", ct: Ct);
        await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, because: "picker should start");
        await inspector.PickerCancelAsync(Ct);
        var cancelled = await pick;
        Assert.True(cancelled.IsError);
        Assert.Contains("cancelled by another client", cancelled.Text);
    }

    [Fact]
    public void Text_never_cuts_a_surrogate_pair()
    {
        var emoji = new string('a', 78) + "😀😀";
        var quoted = ToolText.Quote(emoji, 80);
        Assert.Equal("\"" + new string('a', 78) + "…\"", quoted);
        Assert.Equal("ab", ToolText.Cut("ab😀", 3));
        Assert.Equal("ab😀", ToolText.Cut("ab😀c", 4));
    }
}
