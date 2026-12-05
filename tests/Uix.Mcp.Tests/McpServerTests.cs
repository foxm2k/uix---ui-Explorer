using System.Diagnostics;
using System.Text.Json.Nodes;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>
/// <see cref="McpHost"/> end to end in this process: MCP over anonymous pipes → <c>Uix.Client</c> → real daemon RPC server
/// on a fake platform (no hooks, no UIA). Covers the tools, limits, errors, the pick and the lifetime rules of S9.
/// </summary>
public sealed class McpServerTests : IAsyncDisposable
{
    private readonly TestDaemon _daemon = new();
    private InProcessMcp? _mcp;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Initialize_reports_the_server_its_tools_capability_and_usage_instructions()
    {
        await StartAsync();
        var result = _mcp!.InitializeResult;
        Assert.Equal("uix", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        var instructions = result.GetProperty("instructions").GetString()!;
        Assert.Contains("uix_selector_validate", instructions);
        Assert.True(instructions.Length < 4096, "Claude Code truncates server instructions at 4096 characters");
        Assert.Contains("tech::", instructions, StringComparison.Ordinal); // S18: multi-tech in the instructions
        Assert.Contains("uix_element_from_point { tech }", instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tools_list_has_the_tools_of_spec_7_2_with_annotations()
    {
        var client = await StartAsync();
        var tools = await client.ListToolsAsync(Ct);
        Assert.Equal(
            ["uix_annotated_screenshot", "uix_element_from_point", "uix_element_properties", "uix_element_screenshot", "uix_highlight",
             "uix_highlight_clear", "uix_page_snapshot", "uix_pick", "uix_selector_build", "uix_selector_generate", "uix_selector_validate",
             "uix_tree_ancestors", "uix_tree_children", "uix_tree_roots"],
            tools.Select(t => t.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        foreach (var tool in tools)
        {
            var name = tool.GetProperty("name").GetString();
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()));
            Assert.Equal(name != "uix_pick", tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Assert.False(tool.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        }

        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Tree_children_pages_with_a_small_default_and_says_how_to_continue()
    {
        _daemon.Elements.ChildCount = 120;
        var client = await StartAsync();

        var roots = await client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.False(roots.IsError, roots.Text);
        Assert.Contains("e:1 pane \"Desktop 1\" class=\"#32769\"", roots.Text);
        Assert.Contains("uix_tree_children with elementId=e:1", roots.Text);
        Assert.Contains("Drivers: uia ready.", roots.Text); // S18: which tech:: prefixes work here

        var page = await client.CallToolAsync("uix_tree_children", new JsonObject { ["elementId"] = FakeElementService.WindowId }, ct: Ct);
        Assert.False(page.IsError, page.Text);
        Assert.StartsWith("Children 1-50 of 120 of e:2 (control view):", page.Text);
        Assert.Contains("e:100 button \"Element 0\" aid=\"el0\" rect=0,0,80,100 fake.exe pid=4242", page.Text);
        Assert.Contains("70 more: call uix_tree_children again with offset=50.", page.Text);
        Assert.Equal(50, page.Structured!.Value.GetProperty("nodes").GetArrayLength());
        Assert.Equal(120, page.Structured.Value.GetProperty("total").GetInt32());

        var last = await client.CallToolAsync("uix_tree_children",
            new JsonObject { ["elementId"] = FakeElementService.WindowId, ["offset"] = 100, ["view"] = "raw" }, ct: Ct);
        Assert.StartsWith("Children 101-120 of 120 of e:2 (raw view):", last.Text);
        Assert.DoesNotContain("more", last.Text);
        Assert.Contains(_daemon.Elements.Calls, c => c is { Method: "children", View: Protocol.Dtos.TreeView.Raw });
    }

    [Fact]
    public async Task Invalid_arguments_are_tool_errors_the_model_can_correct()
    {
        var client = await StartAsync();

        var tooMany = await client.CallToolAsync("uix_tree_children", new JsonObject { ["elementId"] = "e:2", ["limit"] = 501 }, ct: Ct);
        Assert.True(tooMany.IsError);
        Assert.Contains("limit must be between 1 and 500 (got 501)", tooMany.Text);

        var unknown = await client.CallToolAsync("uix_tree_children", new JsonObject { ["elementId"] = "e:2", ["depth"] = 3 }, ct: Ct);
        Assert.True(unknown.IsError);
        Assert.Contains("Invalid arguments for uix_tree_children", unknown.Text);
        Assert.Contains("depth", unknown.Text);

        var missing = await client.CallToolAsync("uix_element_properties", ct: Ct);
        Assert.True(missing.IsError);
        Assert.Contains("elementId", missing.Text);

        var badEnum = await client.CallToolAsync("uix_tree_roots", new JsonObject { ["view"] = "everything" }, ct: Ct);
        Assert.True(badEnum.IsError);

        var protocol = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = "bogus" }, ct: Ct);
        Assert.True(protocol.IsError);
        Assert.StartsWith("InvalidParams: ", protocol.Text);

        var response = await client.RequestAsync("tools/call", new JsonObject { ["name"] = "uix_click", ["arguments"] = new JsonObject() }, ct: Ct);
        Assert.Equal(-32602, response.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Validate_reports_count_segments_and_truncation_with_a_small_default()
    {
        _daemon.Elements.ChildCount = 30;
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window[aid=\"FakeWindow\"] > button" }, ct: Ct);
        Assert.False(result.IsError, result.Text);
        Assert.Matches(@"^30 matches in \d+ ms\.", result.Text);
        Assert.Contains("Candidates per segment: window[aid=\"FakeWindow\"] -> 1 | button -> 30", result.Text);
        Assert.Contains("First 20 of 30 matches:", result.Text);
        Assert.Contains("10 more not shown: make the selector more specific or raise maxResults (at most 200).", result.Text);
        var structured = result.Structured!.Value;
        Assert.Equal(30, structured.GetProperty("count").GetInt32());
        Assert.True(structured.GetProperty("truncated").GetBoolean());
        Assert.Equal(20, structured.GetProperty("matches").GetArrayLength());

        var none = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window > edit" }, ct: Ct);
        Assert.False(none.IsError);
        Assert.Contains("0 matches", none.Text);
        Assert.Contains("the first segment with 0 candidates", none.Text);
    }

    [Fact]
    public async Task Syntax_errors_name_the_position_with_a_caret_and_the_syntax()
    {
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window[aid=\"x\" >> button" }, ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("SelectorSyntax: the selector does not parse.", result.Text);
        Assert.Contains("error SyntaxError at 15-", result.Text);
        Assert.Contains("  window[aid=\"x\" >> button\n" + new string(' ', 17) + "^", result.Text.ReplaceLineEndings("\n"));
        Assert.Contains("Selector syntax (CSS-like)", result.Text);
        Assert.Contains("~= (fuzzy", result.Text); // S11: agents learn the fuzzy operator and its threshold
        Assert.Contains("[name~=\"Speichern\" 0.7]", result.Text);
    }

    [Fact]
    public async Task Spatial_anchors_are_explained_and_counted_through_the_tool()
    {
        var client = await StartAsync();
        var tools = await client.ListToolsAsync(Ct);
        var description = tools.Single(t => t.GetProperty("name").GetString() == "uix_selector_validate").GetProperty("description").GetString()!;
        Assert.Contains(":right-of(anchor)", description);
        Assert.Contains("labeledby", description);

        var result = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window >> button:below(button[aid=\"el1\"])" }, ct: Ct);
        Assert.False(result.IsError);
        Assert.Contains("(anchor 1: button[aid=\"el1\"] -> 1)", result.Text);
    }

    [Fact]
    public async Task Fuzzy_selectors_work_through_the_tool_and_regex_lookalikes_are_flagged()
    {
        var client = await StartAsync();
        var tools = await client.ListToolsAsync(Ct);
        var validate = tools.Single(t => t.GetProperty("name").GetString() == "uix_selector_validate");
        Assert.Contains("~= (fuzzy", validate.GetProperty("description").GetString());

        var warned = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window >> button[name~=\"^Element\"]" }, ct: Ct);
        Assert.False(warned.IsError);
        Assert.Contains("FuzzyLooksLikeRegex", warned.Text);
    }

    [Fact]
    public async Task Semantic_errors_are_tool_errors_with_diagnostics()
    {
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = "window[color=\"red\"]" }, ct: Ct);
        Assert.True(result.IsError, result.Text);
        Assert.Contains("error UnknownKey at 7-12", result.Text);
    }

    [Fact]
    public async Task Stale_elements_are_reported_with_what_to_do_next()
    {
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = "e:9999" }, ct: Ct);
        Assert.True(result.IsError);
        Assert.StartsWith("ElementStale: ", result.Text);
        Assert.Contains("look it up again", result.Text);
        Assert.Null(result.Structured);
    }

    [Fact]
    public async Task Properties_path_point_generate_build_and_highlight_proxy_the_protocol()
    {
        var client = await StartAsync();

        var properties = await client.CallToolAsync("uix_element_properties", new JsonObject { ["elementId"] = "e:101" }, ct: Ct);
        Assert.Contains("AutomationId: el0", properties.Text);
        Assert.Contains("Patterns: Invoke", properties.Text);

        var path = await client.CallToolAsync("uix_tree_ancestors", new JsonObject { ["elementId"] = "e:101" }, ct: Ct);
        Assert.Contains("Path from the desktop to e:101 (3 levels):", path.Text);
        Assert.Contains("\n    e:101 button \"Element 1\"", path.Text.ReplaceLineEndings("\n"));

        var point = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = 5, ["y"] = 250 }, ct: Ct);
        Assert.Contains("Element at 5,250:\ne:102 button \"Element 2\"", point.Text);

        // S14: an explicit driver that the daemon does not have is a tool error with a hint.
        var foreign = await client.CallToolAsync("uix_element_from_point", new JsonObject { ["x"] = 5, ["y"] = 250, ["tech"] = "java" }, ct: Ct);
        Assert.True(foreign.IsError);
        Assert.Contains("UnsupportedTech", foreign.Text);
        Assert.Contains("omit 'tech'", foreign.Text);

        var generated = await client.CallToolAsync("uix_selector_generate", new JsonObject { ["elementId"] = "e:101" }, ct: Ct);
        Assert.False(generated.IsError, generated.Text);
        Assert.StartsWith("Selector for e:101 (unique, validated):", generated.Text);
        var model = generated.Structured!.Value.GetProperty("model");
        var selector = generated.Structured.Value.GetProperty("text").GetString()!;
        Assert.Contains("aid=\"el1\"", selector);

        var built = await client.CallToolAsync("uix_selector_build", new JsonObject { ["model"] = JsonNode.Parse(model.GetRawText()) }, ct: Ct);
        Assert.False(built.IsError, built.Text);
        Assert.Equal($"Selector: {selector}", built.Text);

        var highlight = await client.CallToolAsync("uix_highlight", new JsonObject
        {
            ["targets"] = new JsonArray(new JsonObject { ["elementId"] = "e:101" }, new JsonObject { ["rect"] = new JsonObject { ["x"] = 1, ["y"] = 2, ["width"] = 3, ["height"] = 4 } }),
            ["color"] = "#FF0000",
            ["durationMs"] = 5000,
        }, ct: Ct);
        Assert.False(highlight.IsError, highlight.Text);
        Assert.Matches("^Highlight h:\\d+ shows 2 targets for 5000 ms", highlight.Text);
        Assert.Equal(2, _daemon.Highlight.Visible.Count);

        var cleared = await client.CallToolAsync("uix_highlight_clear", ct: Ct);
        Assert.Equal("Highlight cleared.", cleared.Text);
        await Wait.UntilAsync(() => _daemon.Highlight.Visible.Count == 0);
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Element_screenshot_returns_an_image_content_and_structured_content_without_data()
    {
        var client = await StartAsync();
        var shot = await client.CallToolAsync("uix_element_screenshot", new JsonObject { ["elementId"] = "e:102", ["padding"] = 4 }, ct: Ct);

        Assert.False(shot.IsError, shot.Text);
        // 0,200,80,100 plus 4 px padding, clipped at the left edge of the (fake) screen.
        Assert.Equal("Screenshot of e:102: 84x108 px PNG of the screen area 0,196,84,108 (physical pixels).", shot.Text);
        var blocks = shot.Content!;
        Assert.Equal(["text", "image"], blocks.Select(b => b.GetProperty("type").GetString()));
        var image = blocks[1];
        Assert.Equal("image/png", image.GetProperty("mimeType").GetString());
        var png = PngTestDecoder.Decode(Convert.FromBase64String(image.GetProperty("data").GetString()!));
        Assert.Equal((84, 108), (png.Width, png.Height));

        var structured = shot.Structured!.Value;
        Assert.False(structured.TryGetProperty("data", out _));
        Assert.Equal("image/png", structured.GetProperty("mimeType").GetString());
        Assert.Equal(84, structured.GetProperty("width").GetInt32());
        Assert.False(structured.GetProperty("occluded").GetBoolean());

        // The MCP default maxDimension (1568) reaches the daemon.
        Assert.Equal(McpLimits.DefaultScreenshotDimension, _daemon.Screen.Captures.Single().MaxDimension);
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Page_snapshot_returns_the_outline_with_the_mcp_budgets()
    {
        var client = await StartAsync();
        var snapshot = await client.CallToolAsync("uix_page_snapshot", new JsonObject { ["elementId"] = "e:2" }, ct: Ct);

        Assert.False(snapshot.IsError, snapshot.Text);
        var lines = snapshot.Text.Split('\n');
        Assert.Matches(@"^Snapshot \(6 lines, \d+ ms\):$", lines[0]);
        Assert.Equal("window \"Fake App\" e:2 fake.exe", lines[1]);
        Assert.StartsWith("  button \"Element 0", lines[2], StringComparison.Ordinal);
        Assert.EndsWith(" e:100", lines[2], StringComparison.Ordinal);
        var structured = snapshot.Structured!.Value;
        Assert.False(structured.TryGetProperty("text", out _)); // the text is the text content
        Assert.Equal(6, structured.GetProperty("nodes").GetArrayLength());

        // MCP defaults are smaller than the protocol's; a cut snapshot names the element to continue from.
        var cut = await client.CallToolAsync("uix_page_snapshot", new JsonObject { ["selector"] = "window[name=\"Fake App\"]", ["maxNodes"] = 2 }, ct: Ct);
        Assert.False(cut.IsError, cut.Text);
        Assert.StartsWith("Snapshot (2 lines of 6 elements, cut", cut.Text, StringComparison.Ordinal);
        Assert.EndsWith("call again with elementId=e:101 for the subtree", cut.Text, StringComparison.Ordinal);

        var many = await client.CallToolAsync("uix_page_snapshot", new JsonObject { ["selector"] = "window >> button" }, ct: Ct);
        Assert.True(many.IsError);
        Assert.Contains("matches 5 elements", many.Text, StringComparison.Ordinal);
        Assert.Empty(client.WireViolations);
    }

    [Theory]
    [InlineData("""{}""", "exactly one of elementId or selector")]
    [InlineData("""{"elementId":"e:2","selector":"window"}""", "exactly one of elementId or selector")]
    [InlineData("""{"elementId":"e:2","maxNodes":501}""", "maxNodes must be between 1 and 500")]
    [InlineData("""{"elementId":"e:2","maxChars":999}""", "maxChars must be between 1000 and 100000")]
    public async Task Page_snapshot_checks_its_arguments(string arguments, string expected)
    {
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_page_snapshot", JsonNode.Parse(arguments)!.AsObject(), ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains(expected, result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Annotated_screenshot_returns_image_legend_and_structured_content_without_data()
    {
        _daemon.Screen.ProcessAt = _ => 4242; // the fake app owns every point: all buttons are visible
        var client = await StartAsync();
        var shot = await client.CallToolAsync("uix_annotated_screenshot", new JsonObject { ["elementId"] = "e:2", ["maxDimension"] = 400, ["maxMarks"] = 3 }, ct: Ct);

        Assert.False(shot.IsError, shot.Text);
        var lines = shot.Text.Split('\n');
        Assert.Equal("Annotated screenshot: 400x300 px PNG of the screen area 0,0,800,600 (physical pixels), scaled by 0.5, 3 marks (mark N = element e:N).", lines[0]);
        Assert.StartsWith("100 → e:100 button \"Element 0", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("102 → e:102 button \"Element 2", lines[3], StringComparison.Ordinal);
        Assert.StartsWith("… more interactive elements than marks", lines[4], StringComparison.Ordinal);
        Assert.Equal(["text", "image"], shot.Content!.Select(b => b.GetProperty("type").GetString()));
        var png = PngTestDecoder.Decode(Convert.FromBase64String(shot.Content![1].GetProperty("data").GetString()!));
        Assert.Equal((400, 300), (png.Width, png.Height));
        var structured = shot.Structured!.Value;
        Assert.False(structured.TryGetProperty("data", out _));
        Assert.Equal(3, structured.GetProperty("marks").GetArrayLength());
        Assert.True(structured.GetProperty("truncated").GetBoolean());

        // The MCP defaults reach the daemon: 40 marks (all 5 fit), the long edge 1568.
        var defaults = await client.CallToolAsync("uix_annotated_screenshot", new JsonObject { ["elementId"] = "e:2" }, ct: Ct);
        Assert.False(defaults.IsError, defaults.Text);
        Assert.Contains("5 marks", defaults.Text, StringComparison.Ordinal);
        Assert.Equal(McpLimits.DefaultScreenshotDimension, _daemon.Screen.Captures.Last().MaxDimension);

        var bad = await client.CallToolAsync("uix_annotated_screenshot", new JsonObject { ["elementId"] = "e:2", ["maxMarks"] = 101 }, ct: Ct);
        Assert.True(bad.IsError);
        Assert.Contains("maxMarks must be between 1 and 100", bad.Text, StringComparison.Ordinal);
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task Element_screenshot_scales_reports_occlusion_and_takes_rectangles()
    {
        _daemon.Screen.ProcessAt = _ => 31337;
        var client = await StartAsync();
        var shot = await client.CallToolAsync("uix_element_screenshot", new JsonObject { ["elementId"] = "e:2", ["maxDimension"] = 400 }, ct: Ct);
        Assert.False(shot.IsError, shot.Text);
        Assert.Contains("400x300 px", shot.Text);
        Assert.Contains("scaled by 0.5", shot.Text);
        Assert.Contains("Occluded: another window covers part of the element", shot.Text);

        var rect = await client.CallToolAsync("uix_element_screenshot",
            new JsonObject { ["rect"] = new JsonObject { ["x"] = 10, ["y"] = 20, ["width"] = 30, ["height"] = 40 } }, ct: Ct);
        Assert.False(rect.IsError, rect.Text);
        Assert.StartsWith("Screenshot of the rectangle: 30x40 px", rect.Text);
        Assert.DoesNotContain("Occluded", rect.Text);
    }

    [Theory]
    [InlineData("""{}""", "exactly one of elementId or rect")]
    [InlineData("""{"elementId":"e:100","rect":{"x":0,"y":0,"width":1,"height":1}}""", "exactly one of elementId or rect")]
    [InlineData("""{"elementId":"e:100","maxDimension":4097}""", "maxDimension must be between 16 and 4096")]
    [InlineData("""{"elementId":"e:100","padding":501}""", "padding must be between 0 and 500")]
    [InlineData("""{"elementId":"e:100","format":"jpeg"}""", "Invalid arguments")]
    public async Task Element_screenshot_argument_errors_are_tool_errors(string arguments, string message)
    {
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_element_screenshot", JsonNode.Parse(arguments)!.AsObject(), ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains(message, result.Text);
        Assert.Empty(_daemon.Screen.Captures);
    }

    [Fact]
    public async Task Element_screenshot_of_an_offscreen_element_explains_what_to_do()
    {
        _daemon.Elements.Offscreen.Add(3);
        var client = await StartAsync();
        var result = await client.CallToolAsync("uix_element_screenshot", new JsonObject { ["elementId"] = "e:103" }, ct: Ct);
        Assert.True(result.IsError);
        Assert.StartsWith("NotCapturable: Element e:103 is offscreen", result.Text);
        Assert.Contains("scroll the element into view or bring its window to the front", result.Text);
        Assert.Single(result.Content!);
    }

    [Fact]
    public async Task Pick_returns_the_clicked_element_with_path_and_selector()
    {
        var client = await StartAsync();
        var pick = client.CallToolAsync("uix_pick", ct: Ct);
        var input = await PickerInputAsync();
        input.Move(5, 150);
        input.Click(5, 150);

        var result = await pick;
        Assert.False(result.IsError, result.Text);
        Assert.StartsWith("Picked: e:101 button \"Element 1\" aid=\"el1\"", result.Text);
        Assert.Contains("Path: window \"Fake App\" > button \"Element 1\"", result.Text);
        Assert.Contains("Selector (unique, validated): ", result.Text);
        Assert.Equal("el1", result.Structured!.Value.GetProperty("node").GetProperty("aid").GetString());
        Assert.True(result.Structured.Value.GetProperty("unique").GetBoolean());
    }

    [Fact]
    public async Task Pick_cancelled_by_the_user_or_after_the_timeout_is_reported_and_leaves_no_picker()
    {
        var client = await StartAsync();
        var pick = client.CallToolAsync("uix_pick", ct: Ct);
        (await PickerInputAsync()).Escape();
        var cancelled = await pick;
        Assert.True(cancelled.IsError);
        Assert.Contains("The user cancelled the pick (Esc)", cancelled.Text);

        var sw = Stopwatch.StartNew();
        var timedOut = await client.CallToolAsync("uix_pick", new JsonObject { ["timeoutMs"] = 1000 }, ct: Ct);
        Assert.True(timedOut.IsError);
        Assert.Contains("Nothing was picked within 1 s, so the picker was cancelled.", timedOut.Text);
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => !_daemon.Server.Picker.IsActive && _daemon.Platform.Input!.Stopped);

        var tooShort = await client.CallToolAsync("uix_pick", new JsonObject { ["timeoutMs"] = 10 }, ct: Ct);
        Assert.True(tooShort.IsError);
        Assert.Contains("timeoutMs must be between 1000 and 300000", tooShort.Text);
    }

    [Fact]
    public async Task Only_one_pick_runs_at_a_time()
    {
        var client = await StartAsync();
        var first = client.CallToolAsync("uix_pick", ct: Ct);
        var input = await PickerInputAsync();
        var second = await client.CallToolAsync("uix_pick", ct: Ct);
        Assert.True(second.IsError);
        Assert.Contains("A pick is already running", second.Text);
        input.Escape();
        Assert.True((await first).IsError);
    }

    [Fact]
    public async Task Eof_during_a_pick_ends_the_server_at_once_and_the_daemon_ends_the_picker()
    {
        var client = await StartAsync();
        await client.SendRequestAsync("tools/call", new JsonObject { ["name"] = "uix_pick", ["arguments"] = new JsonObject() }, Ct);
        var input = await PickerInputAsync();

        var sw = Stopwatch.StartNew();
        await client.CloseInputAsync();
        Assert.Equal(0, await _mcp!.Run.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"server needed {sw.ElapsedMilliseconds} ms after EOF");
        await Wait.UntilAsync(() => input.Stopped && !_daemon.Server.Picker.IsActive, because: "hooks and overlay must go with the connection");
        await Wait.UntilAsync(() => _daemon.Server.ConnectedClients == 0);
    }

    [Fact]
    public async Task Eof_cancels_a_running_request_also_inside_the_daemon()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _daemon.Elements.BeforeFind = async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        };
        var client = await StartAsync();
        await client.SendRequestAsync("tools/call", new JsonObject
        {
            ["name"] = "uix_selector_validate",
            ["arguments"] = new JsonObject { ["text"] = ">> button", ["timeoutMs"] = 60000 },
        }, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var sw = Stopwatch.StartNew();
        await client.CloseInputAsync();
        Assert.Equal(0, await _mcp!.Run.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"server needed {sw.ElapsedMilliseconds} ms after EOF");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3), Ct); // not only after its 60 s timeout
    }

    [Fact]
    public async Task A_stopped_daemon_is_reported_once_and_the_next_call_connects_again()
    {
        var client = await StartAsync();
        Assert.False((await client.CallToolAsync("uix_tree_roots", ct: Ct)).IsError);

        await _daemon.DisposeAsync();
        await Task.Delay(100, Ct);
        var lost = await client.CallToolAsync("uix_tree_roots", timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(lost.IsError);
        Assert.Contains("The Uix daemon has stopped (connection lost)", lost.Text);
        Assert.Contains("no longer valid", lost.Text);

        var unreachable = await client.CallToolAsync("uix_tree_roots", timeout: TimeSpan.FromSeconds(10), ct: Ct);
        Assert.True(unreachable.IsError);
        Assert.Contains("The Uix daemon is not reachable", unreachable.Text);

        await using var second = new TestDaemon(_daemon.PipeName);
        var again = await client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.False(again.IsError, again.Text);
        Assert.Empty(client.WireViolations);
    }

    [Fact]
    public async Task A_daemon_that_stops_during_a_call_gives_a_clear_error_instead_of_hanging()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _daemon.Elements.BeforeFind = async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var client = await StartAsync();
        var call = client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = ">> button", ["timeoutMs"] = 60000 }, ct: Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var sw = Stopwatch.StartNew();
        await _daemon.DisposeAsync();
        var result = await call.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.True(result.IsError);
        Assert.Contains("The Uix daemon has stopped", result.Text);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public async Task Without_a_daemon_and_auto_start_the_call_says_so()
    {
        await using var mcp = await InProcessMcp.StartAsync($"uix.test.none.{Guid.NewGuid():N}", Ct);
        var result = await mcp.Client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.True(result.IsError);
        Assert.Contains("The Uix daemon is not reachable: No Uix daemon is listening", result.Text);
    }

    [Fact]
    public async Task Initialize_and_tools_list_never_connect_to_the_daemon()
    {
        var client = await StartAsync();
        await client.ListToolsAsync(Ct);
        await Task.Delay(100, Ct);
        Assert.Equal(0, _daemon.Server.ConnectedClients);
    }

    public async ValueTask DisposeAsync()
    {
        if (_mcp is not null)
        {
            await _mcp.DisposeAsync();
        }

        await _daemon.DisposeAsync();
    }

    private async Task<McpTestClient> StartAsync()
    {
        _mcp = await InProcessMcp.StartAsync(_daemon.PipeName, Ct);
        return _mcp.Client;
    }

    private async Task<FakeInput> PickerInputAsync()
    {
        await Wait.UntilAsync(() => _daemon.Platform.Input is { Stopped: false } && _daemon.Server.Picker.IsActive, because: "picker should start");
        return _daemon.Platform.Input!;
    }
}
