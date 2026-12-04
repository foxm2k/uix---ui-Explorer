using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>
/// AK-G1/AK-MC1 (SPEC-PHASE4 §2, §9, invariant 21): <c>uix mcp</c> without <c>--allow-actions</c> answers <c>tools/list</c> and
/// <c>initialize.instructions</c> byte for byte as in Phase 3. The snapshots were taken from the real <c>uix.exe mcp</c> on stdout
/// before S22 changed anything in <c>Uix.Mcp</c>; they must never be regenerated to make this test pass.
/// </summary>
public sealed class McpSnapshotTests : IAsyncDisposable
{
    private static readonly string Directory = Path.Combine(RepoPaths.Root, "tests", "Uix.Mcp.Tests", "Snapshots");

    private readonly TestDaemon _daemon = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tools_list_and_instructions_without_the_flag_are_byte_identical_to_phase_3()
    {
        await using var mcp = McpProcess.Start("--pipe", _daemon.PipeName);
        var init = await mcp.Client.InitializeAsync(Ct);
        var tools = await mcp.Client.RequestAsync("tools/list", new System.Text.Json.Nodes.JsonObject(), ct: Ct);
        var toolsRaw = tools.GetProperty("result").GetRawText();
        var instructionsRaw = init.GetProperty("instructions").GetRawText();

        Assert.Equal(await File.ReadAllTextAsync(ToolsFile, Ct), toolsRaw);
        Assert.Equal(await File.ReadAllTextAsync(InstructionsFile, Ct), instructionsRaw);
        Assert.DoesNotContain("uix_click", toolsRaw);
        Assert.Empty(mcp.Client.WireViolations);
    }

    private static string ToolsFile => Path.Combine(Directory, "tools-list.phase3.json");

    private static string InstructionsFile => Path.Combine(Directory, "instructions.phase3.json");

    public async ValueTask DisposeAsync() => await _daemon.DisposeAsync();
}
