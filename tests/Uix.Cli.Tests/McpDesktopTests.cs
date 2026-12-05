using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Cli.Tests;

/// <summary>
/// S9 end to end: the real <c>uix.exe mcp</c> on stdio, the real daemon (auto-started) and the WPF TestApp.
/// AK-M1 (find a button by selector, highlight it, generate a unique selector), AK-M2 (transparent start, clear error when
/// the daemon stops), stdout hygiene and the exit at stdin EOF. <c>uix_pick</c> is not automated here (real hooks would
/// swallow the user's next click); it runs over stdio against the fake platform in <c>Uix.Mcp.Tests</c>.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class McpDesktopTests : IDisposable
{
    private const string Window = "window[process=\"Uix.TestApp.Wpf.exe\"]";
    private const string Button = Window + " >> button[aid=\"ClickTargetButton\"]";
    private static readonly TimeSpan ExitBudget = TimeSpan.FromMilliseconds(1000);

    private readonly string _hangEvent = $@"Local\Uix.McpTests.Hang.{Guid.NewGuid():N}";
    private readonly EventWaitHandle _hang;
    private readonly TestAppSession _app;

    public McpDesktopTests()
    {
        CliDesktopTests.StopDaemon();
        _hang = new EventWaitHandle(false, EventResetMode.AutoReset, _hangEvent);
        _app = TestAppSession.Launch(TestAppKind.Wpf, $"--hang-event {_hangEvent} --hang-ms 6000");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agent_finds_highlights_and_generates_a_unique_selector_for_a_TestApp_button()
    {
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);
        Assert.Equal(14, (await client.ListToolsAsync(Ct)).Length);

        // AK-M2: no daemon was running; the first tool call starts it transparently.
        var found = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Button, ["highlight"] = true }, ct: Ct);
        Assert.False(found.IsError, found.Text);
        Assert.StartsWith("1 match in", found.Text);
        Assert.Contains("highlighted (h:", found.Text);
        var match = found.Structured!.Value.GetProperty("matches")[0];
        Assert.Equal(_app.ProcessId, match.GetProperty("pid").GetInt32());
        var buttonId = match.GetProperty("elementId").GetString()!;
        Assert.Contains($"{buttonId} button \"Click me\" aid=\"ClickTargetButton\"", found.Text);
        await Wait.UntilAsync(() => mcp.Stderr.Contains("starting daemon", StringComparison.Ordinal), because: $"auto-start should be logged on stderr: {mcp.Stderr}");

        // AK-M1: highlight it explicitly, then generate a selector that matches exactly this element.
        var highlight = await client.CallToolAsync("uix_highlight", new JsonObject
        {
            ["targets"] = new JsonArray(new JsonObject { ["elementId"] = buttonId }),
            ["label"] = "MCP",
            ["durationMs"] = 1500,
        }, ct: Ct);
        Assert.False(highlight.IsError, highlight.Text);
        Assert.False((await client.CallToolAsync("uix_highlight_clear", ct: Ct)).IsError);

        var generated = await client.CallToolAsync("uix_selector_generate", new JsonObject { ["elementId"] = buttonId }, ct: Ct);
        Assert.False(generated.IsError, generated.Text);
        Assert.Contains("(unique, validated)", generated.Text);
        var selector = generated.Structured!.Value.GetProperty("text").GetString()!;
        var check = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = selector }, ct: Ct);
        Assert.StartsWith("1 match in", check.Text);
        Assert.Equal(buttonId, check.Structured!.Value.GetProperty("matches")[0].GetProperty("elementId").GetString());

        var properties = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = buttonId }, ct: Ct);
        Assert.Contains("AutomationId: ClickTargetButton", properties.Text);
        Assert.Contains("Invoke", properties.Text);

        var bounds = _app.BoundsOf("ClickTargetButton");
        var atPoint = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = bounds.Center.X, ["y"] = bounds.Center.Y }, ct: Ct);
        Assert.Contains($"{buttonId} button", atPoint.Text);

        var path = await client.CallToolAsync("uix_tree_ancestors", new JsonObject { ["elementId"] = buttonId }, ct: Ct);
        Assert.Contains("window \"Uix TestApp (WPF)\" aid=\"MainWindow\"", path.Text);

        Assert.Empty(client.WireViolations);
        var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(exit);
        Assert.Equal(0, mcp.ExitCode);
        Assert.Equal(0, CliDesktopTests.Uix("status").Exit); // the daemon is shared and stays (like after any CLI call)
    }

    [Fact]
    public async Task Agent_reads_the_window_as_snapshot_and_annotated_screenshot_with_matching_ids()
    {
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);

        // AK-V1 over MCP: the outline names the button with an id that every other tool accepts.
        var snapshot = await client.CallToolAsync("uix_page_snapshot", new JsonObject { ["selector"] = Window }, ct: Ct);
        Assert.False(snapshot.IsError, snapshot.Text);
        var nodes = snapshot.Structured!.Value.GetProperty("nodes").EnumerateArray().ToArray();
        Assert.InRange(nodes.Length, 10, 150);
        var button = nodes.Single(n => n.GetProperty("role").GetString() == "button" && n.TryGetProperty("name", out var name) && name.GetString() == "Click me");
        var buttonId = button.GetProperty("elementId").GetString()!;
        Assert.Contains($"button \"Click me\" {buttonId}", snapshot.Text, StringComparison.Ordinal);
        var props = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = buttonId }, ct: Ct);
        Assert.False(props.IsError, props.Text);
        Assert.Contains("AutomationId: ClickTargetButton", props.Text, StringComparison.Ordinal);

        // The marks of the annotated screenshot are the same ids (registry is shared), the image comes as ImageContent.
        var windowId = nodes[0].GetProperty("elementId").GetString()!;
        var shot = await client.CallToolAsync("uix_annotated_screenshot", new JsonObject { ["elementId"] = windowId }, ct: Ct);
        Assert.False(shot.IsError, shot.Text);
        Assert.Equal(["text", "image"], shot.Content!.Select(b => b.GetProperty("type").GetString()));
        var label = buttonId[2..];
        Assert.Contains($"{label} → {buttonId} button \"Click me\"", shot.Text, StringComparison.Ordinal);
        Assert.False(shot.Structured!.Value.TryGetProperty("data", out _));
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Big_lists_are_limited_and_paged_with_hints()
    {
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);

        var items = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Window + " >> listitem" }, ct: Ct);
        Assert.False(items.IsError, items.Text);
        var count = items.Structured!.Value.GetProperty("count").GetInt32();
        Assert.True(count > 100, $"BigList has only {count} items");
        Assert.Contains($"First 20 of {count} matches:", items.Text);
        Assert.Equal(20, items.Structured.Value.GetProperty("matches").GetArrayLength());

        var list = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Window + " >> list[aid=\"BigList\"]" }, ct: Ct);
        var listId = list.Structured!.Value.GetProperty("matches")[0].GetProperty("elementId").GetString()!;
        var page = await client.CallToolAsync("uix_tree_children", new JsonObject { ["elementId"] = listId }, ct: Ct);
        Assert.Matches(@"^Children 1-50 of \d+ of e:\d+ \(control view\):", page.Text);
        Assert.Contains("more: call uix_tree_children again with offset=50.", page.Text);
        Assert.True(page.Text.Length < 12_000, $"one page is {page.Text.Length} characters");
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task A_stopped_daemon_is_reported_clearly_and_the_next_call_starts_a_new_one()
    {
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);
        var first = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Button }, ct: Ct);
        Assert.False(first.IsError, first.Text);

        Assert.Equal(0, CliDesktopTests.Uix("stop").Exit);
        await Wait.UntilAsync(() => CliDesktopTests.Uix("status").Exit != 0, TimeSpan.FromSeconds(10), "daemon should stop");

        var sw = Stopwatch.StartNew();
        var lost = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Button }, timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(lost.IsError);
        Assert.Contains("The Uix daemon has stopped (connection lost)", lost.Text);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"the error took {sw.Elapsed.TotalSeconds:0.0} s");

        var again = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Button }, ct: Ct);
        Assert.False(again.IsError, again.Text);
        Assert.StartsWith("1 match in", again.Text);
        Assert.Equal(2, CountOf(mcp.Stderr, "starting daemon"));
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Stdin_eof_while_a_call_waits_on_a_hung_app_ends_the_process_at_once()
    {
        await using var mcp = McpProcess.Start();
        var client = mcp.Client;
        await client.InitializeAsync(Ct);
        var found = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Button }, ct: Ct);
        var buttonId = found.Structured!.Value.GetProperty("matches")[0].GetProperty("elementId").GetString()!;

        _hang.Set();
        await Task.Delay(300, Ct);
        await client.SendRequestAsync("tools/call", new JsonObject
        {
            ["name"] = "uix_element_properties",
            ["arguments"] = new JsonObject { ["elementId"] = buttonId },
        }, Ct);
        await Task.Delay(500, Ct); // the call now waits for the hung TestApp (UIA timeout ~5 s)

        var exit = await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        TestContext.Current.TestOutputHelper?.WriteLine($"exit after EOF with a hung call: {exit?.TotalMilliseconds:0} ms");
        Assert.NotNull(exit);
        Assert.True(exit < ExitBudget, $"uix mcp needed {exit!.Value.TotalMilliseconds:0} ms after EOF");
        Assert.Equal(0, mcp.ExitCode);
        Assert.False(Process.GetProcesses().Any(p => p.Id == mcp.Id), "uix mcp is still in the process list");
        Assert.Empty(client.WireViolations);
    }

    public void Dispose()
    {
        _app.Dispose();
        _hang.Dispose();
        CliDesktopTests.Uix("stop");
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
