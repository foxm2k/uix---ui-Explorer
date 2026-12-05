using System.Text.Json;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>
/// The read-only tool list as a contract (invariant 21):
/// <list type="bullet">
/// <item>AK-G1/AK-MC1 (SPEC-PHASE4 §2, §9): the first 12 tools of <c>uix mcp</c> without <c>--allow-actions</c> are byte for byte the
/// Phase 3 tools. The Phase 3 snapshots were taken from the real <c>uix.exe mcp</c> on stdout before S22 changed anything in
/// <c>Uix.Mcp</c>; they must never be regenerated.</item>
/// <item>AK-V3 (SPEC-PHASE5 §5.6, D12): the whole list (14 tools, the page tools of S26 13th and 14th) and the instructions are byte for
/// byte the Phase 5 snapshots; the instructions name both page tools and the e:N marks and stay below 4096 characters.</item>
/// </list>
/// Set <c>UIX_RECORD_MCP_SNAPSHOTS=1</c> once to write missing Phase 5 snapshots (never the Phase 3 ones, never an existing file).
/// </summary>
public sealed class McpSnapshotTests : IAsyncDisposable
{
    private static readonly string Directory = Path.Combine(RepoPaths.Root, "tests", "Uix.Mcp.Tests", "Snapshots");

    private readonly TestDaemon _daemon = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Read_only_tools_keep_the_phase_3_tools_byte_identical_and_match_the_phase_5_snapshots()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        var init = await mcp.Client.InitializeAsync(Ct);
        var tools = await mcp.Client.RequestAsync("tools/list", new System.Text.Json.Nodes.JsonObject(), ct: Ct);
        var toolsRaw = tools.GetProperty("result").GetRawText();
        var instructions = init.GetProperty("instructions");
        var instructionsRaw = instructions.GetRawText();

        // Phase 3 as a prefix: the first 12 tools unchanged, in the same order.
        var phase3 = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Directory, "tools-list.phase3.json"), Ct))
            .RootElement.GetProperty("tools").EnumerateArray().Select(t => t.GetRawText()).ToArray();
        var current = tools.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(12, phase3.Length);
        Assert.Equal(phase3, current.Take(12).Select(t => t.GetRawText()));
        Assert.Equal(["uix_page_snapshot", "uix_annotated_screenshot"], current.Skip(12).Select(t => t.GetProperty("name").GetString()));
        Assert.DoesNotContain("uix_click", toolsRaw);
        Assert.DoesNotContain("watch", toolsRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("record", toolsRaw, StringComparison.OrdinalIgnoreCase);

        var text = instructions.GetString()!;
        Assert.True(text.Length < McpHost.MaxInstructionsLength, $"{text.Length} characters");
        Assert.Contains("uix_page_snapshot", text, StringComparison.Ordinal);
        Assert.Contains("uix_annotated_screenshot", text, StringComparison.Ordinal);
        Assert.Contains("marks N are the elements e:N", text, StringComparison.Ordinal);

        await AssertSnapshotAsync("tools-list.phase5.json", toolsRaw);
        await AssertSnapshotAsync("instructions.phase5.json", instructionsRaw);
        Assert.Empty(mcp.Client.WireViolations);
    }

    public async ValueTask DisposeAsync() => await _daemon.DisposeAsync();

    private static async Task AssertSnapshotAsync(string name, string actual)
    {
        var file = Path.Combine(Directory, name);
        if (!File.Exists(file) && Environment.GetEnvironmentVariable("UIX_RECORD_MCP_SNAPSHOTS") == "1")
        {
            await File.WriteAllTextAsync(file, actual, Ct);
        }

        Assert.True(File.Exists(file), $"{name} is missing (record it once with UIX_RECORD_MCP_SNAPSHOTS=1)");
        Assert.Equal(await File.ReadAllTextAsync(file, Ct), actual);
    }
}
