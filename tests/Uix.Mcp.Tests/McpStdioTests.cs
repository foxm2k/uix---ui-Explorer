using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>
/// The real <c>uix.exe mcp</c> as a child process on stdio, like an MCP host starts it, against a test daemon with a fake
/// platform (<c>--pipe</c>: no auto-start, no hooks, no real desktop). Checks the stdio hygiene byte by byte and the
/// lifetime at stdin EOF. Claude Code closes stdin and kills the process tree 300 ms later, so the exit must be fast.
/// </summary>
public sealed class McpStdioTests : IAsyncDisposable
{
    private static readonly TimeSpan ExitBudget = TimeSpan.FromMilliseconds(1000);

    private readonly TestDaemon _daemon = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stdout_carries_only_mcp_messages_and_logs_go_to_stderr()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName, "--verbose");
        var client = mcp.Client;
        var init = await client.InitializeAsync(Ct);
        Assert.Equal("uix", init.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal(11, (await client.ListToolsAsync(Ct)).Length);

        // A mix of results, tool errors and a protocol error; non-ASCII text on the way in and out.
        Assert.False((await client.CallToolAsync("uix_tree_roots", ct: Ct)).IsError);
        var syntax = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window[name=\"Ä…\"" }, ct: Ct);
        Assert.True(syntax.IsError);
        Assert.Contains("window[name=\"Ä…\"", syntax.Text);
        Assert.True((await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = "e:4711" }, ct: Ct)).IsError);
        var unknown = await client.RequestAsync("tools/call", new JsonObject { ["name"] = "nope", ["arguments"] = new JsonObject() }, ct: Ct);
        Assert.True(unknown.TryGetProperty("error", out _));

        var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(exit);
        Assert.Equal(0, mcp.ExitCode);
        await client.OutputClosed.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Empty(client.WireViolations);
        Assert.True(client.Lines.Count >= 6, $"only {client.Lines.Count} lines on stdout");
        var stderr = mcp.Stderr;
        Assert.Contains("uix mcp:", stderr);
        Assert.Contains("ready on stdio (11 tools)", stderr);
        Assert.Contains("connected to daemon 9.9.9-test", stderr);
        Assert.Contains("input closed (EOF): shutting down", stderr);
        Assert.DoesNotContain(client.Lines, line => line.Contains("uix mcp:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stdin_eof_ends_the_process_at_once_and_closes_the_daemon_pipe()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        await mcp.Client.InitializeAsync(Ct);
        Assert.False((await mcp.Client.CallToolAsync("uix_tree_roots", ct: Ct)).IsError);
        Assert.Equal(1, _daemon.Server.ConnectedClients);

        var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        TestContext.Current.TestOutputHelper?.WriteLine($"exit after EOF: {exit?.TotalMilliseconds:0} ms");
        Assert.NotNull(exit);
        Assert.True(exit < ExitBudget, $"uix mcp needed {exit!.Value.TotalMilliseconds:0} ms after EOF");
        Assert.Equal(0, mcp.ExitCode);
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 0, because: "the daemon pipe must be closed");
        Assert.False(Process.GetProcesses().Any(p => p.Id == mcp.Id), "uix mcp is still in the process list");
    }

    [Fact]
    public async Task Stdin_eof_during_a_pick_ends_the_process_and_the_picker()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        await mcp.Client.InitializeAsync(Ct);
        await mcp.Client.SendRequestAsync("tools/call", new JsonObject { ["name"] = "uix_pick", ["arguments"] = new JsonObject() }, Ct);
        await Wait.UntilAsync(() => _daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker should start");
        var input = _daemon.Platform.Input!;

        var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        TestContext.Current.TestOutputHelper?.WriteLine($"exit after EOF during pick: {exit?.TotalMilliseconds:0} ms");
        Assert.NotNull(exit);
        Assert.True(exit < ExitBudget, $"uix mcp needed {exit!.Value.TotalMilliseconds:0} ms after EOF");
        await Wait.UntilAsync(() => input.Stopped && !_daemon.Server.Picker.IsActive, because: "hooks and overlay must go with the connection");
    }

    [Fact]
    public async Task A_pick_with_the_fake_platform_returns_a_unique_selector_over_stdio()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        await mcp.Client.InitializeAsync(Ct);
        var pick = mcp.Client.CallToolAsync("uix_pick", ct: Ct);
        await Wait.UntilAsync(() => _daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker should start");
        _daemon.Platform.Input!.Move(5, 350);
        _daemon.Platform.Input.Click(5, 350);

        var result = await pick;
        Assert.False(result.IsError, result.Text);
        Assert.Contains("Picked: e:103 button \"Element 3\"", result.Text);
        var selector = result.Structured!.Value.GetProperty("selector").GetString()!;

        var check = await mcp.Client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = selector }, ct: Ct);
        Assert.StartsWith("1 match in", check.Text);
        Assert.Contains("e:103 button", check.Text);
        Assert.Empty(mcp.Client.WireViolations);
    }

    [Fact]
    public async Task A_stopped_daemon_gives_a_clear_error_over_stdio()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        await mcp.Client.InitializeAsync(Ct);
        Assert.False((await mcp.Client.CallToolAsync("uix_tree_roots", ct: Ct)).IsError);

        await _daemon.DisposeAsync();
        var sw = Stopwatch.StartNew();
        var result = await mcp.Client.CallToolAsync("uix_tree_roots", timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("The Uix daemon has stopped", result.Text);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:0.0} s");
        await Wait.UntilAsync(() => mcp.Stderr.Contains("connection to the daemon was lost", StringComparison.Ordinal),
            because: $"stderr should log the loss: {mcp.Stderr}");
    }

    public async ValueTask DisposeAsync() => await _daemon.DisposeAsync();
}
