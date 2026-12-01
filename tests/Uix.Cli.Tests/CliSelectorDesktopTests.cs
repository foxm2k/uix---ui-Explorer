using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using FlaUI.UIA3;
using Uix.Tests.Shared;
using static Uix.Cli.Tests.CliDesktopTests;

namespace Uix.Cli.Tests;

/// <summary>
/// <c>uix validate</c> and <c>uix highlight</c> end-to-end against the real daemon and the WPF TestApp. Highlights are
/// verified through UIA from outside: visible overlay windows of the daemon (class <c>Uix.HighlightOverlay</c>) appear
/// as top-level elements; hidden ones do not.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliSelectorDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"]";
    private const string Invoices = Wpf + " >> listitem[name=~\"^Rechnung \\d+$\"]";

    private readonly TestAppSession _app;
    private readonly UIA3Automation _automation = new();

    public CliSelectorDesktopTests()
    {
        StopDaemon();
        _app = TestAppSession.Launch();
    }

    [Fact]
    public void Validate_prints_count_segments_and_matches()
    {
        var result = Run("validate", Invoices);
        Assert.Equal(0, result.Exit);
        Assert.Matches(@"^3 matches in \d+ ms", result.Out);
        Assert.Matches(@"(?m)^  window\[process=""Uix\.TestApp\.Wpf\.exe""\]\s+→ 1\r?$", result.Out);
        Assert.Matches(@"(?m)^  listitem\[name=~""\^Rechnung \\d\+\$""\]\s+→ 3\r?$", result.Out);
        Assert.Contains("listitem  \"Rechnung 1001\"", result.Out);
        Assert.Contains("listitem  \"Rechnung 1003\"", result.Out);
        Assert.DoesNotContain("Gutschrift", result.Out);
    }

    [Fact]
    public void Validate_json_returns_usable_element_ids()
    {
        var result = Run("validate", $"{Wpf} >> button[aid=\"ClickTargetButton\"]", "--json");
        Assert.Equal(0, result.Exit);
        using var doc = JsonDocument.Parse(result.Out);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        var match = doc.RootElement.GetProperty("matches")[0];
        Assert.Equal("ClickTargetButton", match.GetProperty("aid").GetString());
        Assert.Equal(_app.ProcessId, match.GetProperty("pid").GetInt32());

        var props = Run("props", match.GetProperty("elementId").GetString()!);
        Assert.Matches(@"(?m)^AutomationId\s+ClickTargetButton\r?$", props.Out);
    }

    [Fact]
    public void Validate_truncates_with_max()
    {
        var result = Run("validate", $"{Wpf} >> list[aid=\"BigList\"] > listitem", "--max", "2");
        Assert.Equal(0, result.Exit);
        Assert.StartsWith("500 matches", result.Out);
        Assert.Contains("… 498 more (use --max)", result.Out);
    }

    [Fact]
    public void No_match_exits_with_2()
    {
        var result = Run("validate", $"{Wpf} >> button[aid=\"DoesNotExist\"]");
        Assert.Equal(2, result.Exit);
        Assert.StartsWith("0 matches", result.Out);
    }

    [Fact]
    public void Syntax_error_shows_the_position()
    {
        var result = Run("validate", "window button");
        Assert.Equal(1, result.Exit);
        Assert.Contains("uix: error SyntaxError at 7: Expected '>', '>>' or end of selector", result.Err);
        Assert.Contains("  window button\n         ^", result.Err.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Semantic_errors_and_warnings_are_reported()
    {
        var unknownKey = Run("validate", "window[label=\"x\"]");
        Assert.Equal(1, unknownKey.Exit);
        Assert.Contains("error UnknownKey at 7", unknownKey.Err);

        var invalidRegex = Run("validate", "window[name=~\"(\"]");
        Assert.Equal(1, invalidRegex.Exit);
        Assert.Contains("error InvalidRegex at 13", invalidRegex.Err);

        var unknownRole = Run("validate", $"{Wpf} >> gadget");
        Assert.Equal(2, unknownRole.Exit);
        Assert.Contains("warning UnknownRole", unknownRole.Err);
    }

    [Fact]
    public void Fuzzy_operator_finds_typo_and_umlaut_variants_of_the_TestApp_labels()
    {
        // AK-F1 (SPEC-PHASE2 §10) against the real UIA tree: typos and umlaut variants match with the default 0.8.
        var typo = Run("validate", $"{Wpf} >> button[name~=\"Speicern\"]");
        Assert.Equal(0, typo.Exit);
        Assert.StartsWith("1 match in", typo.Out);
        Assert.Contains("button  \"Speichern\"", typo.Out);

        var umlaut = Run("validate", $"{Wpf} >> button[name~=\"Ubernehmen\"]");
        Assert.StartsWith("2 matches", umlaut.Out);
        Assert.Contains("button  \"Übernehmen\"", umlaut.Out);
        Assert.StartsWith("1 match in", Run("validate", $"{Wpf} >> listitem[name~=\"Umlaut-Eintrag aöü ß\"]").Out);

        // Threshold and ' i' work as specified.
        Assert.StartsWith("3 matches", Run("validate", $"{Wpf} >> button[name~=\"LÖSCHN\" 0.8 i]").Out);
        Assert.Equal(2, Run("validate", $"{Wpf} >> button[name~=\"LÖSCHN\" 0.8]").Exit);
        Assert.Equal(2, Run("validate", $"{Wpf} >> button[name~=\"Speicern\" 0.95]").Exit);
        Assert.StartsWith("3 matches", Run("validate", $"{Wpf} >> list[aid=\"ItemsList\"] > listitem[name~=\"Rechnung 1004\"]").Out);

        // Clearly different texts do not match; a value that looks like a regex is flagged.
        Assert.Equal(2, Run("validate", $"{Wpf} >> button[name~=\"Abbrechen\"]").Exit);
        var lookalike = Run("validate", $"{Wpf} >> button[name~=\"^Speichern$\"]");
        Assert.Contains("warning FuzzyLooksLikeRegex", lookalike.Err);
    }

    [Fact]
    public void Spatial_anchors_print_their_anchor_counts_and_generate_finds_the_label()
    {
        var result = Run("validate", $"{Wpf} >> edit:right-of(text[name=\"Vorname:\"])", "--json");
        Assert.Equal(0, result.Exit);
        using var doc = JsonDocument.Parse(result.Out);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        var anchor = doc.RootElement.GetProperty("segments")[1].GetProperty("anchors")[0];
        Assert.Equal(("text[name=\"Vorname:\"]", 1), (anchor.GetProperty("text").GetString(), anchor.GetProperty("candidates").GetInt32()));

        var text = Run("validate", $"{Wpf} >> edit:right-of(text[name=\"Vorname:\"])");
        Assert.Contains("    anchor 1: text[name=\"Vorname:\"] → 1", text.Out);

        // AK-A1 through the CLI: uix generate gives the unnamed field its label as anchor.
        var id = doc.RootElement.GetProperty("matches")[0].GetProperty("elementId").GetString()!;
        var generated = Run("generate", id);
        Assert.Equal(0, generated.Exit);
        Assert.Contains(">> edit:right-of(text[name=\"Vorname:\"])", generated.Out);

        var missing = Run("validate", $"{Wpf} >> edit:right-of(text[name=\"Gibt es nicht\"])");
        Assert.Equal(2, missing.Exit);
        Assert.Contains("warning AnchorNotFound", missing.Err);
    }

    [Fact]
    public void Expensive_regex_is_cut_off_and_the_daemon_stays_responsive()
    {
        var sw = Stopwatch.StartNew();
        // (a+)+$ backtracks exponentially on the TestApp's bait text "aaa…a!"; the aid filter comes first, so only it is tried.
        var result = Run("validate", $"{Wpf} >> text[aid=\"RegexBaitText\", name=~\"(a+)+$\"]");
        Assert.Contains("warning RegexTimeout", result.Err);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.Equal(0, Run("validate", $"{Wpf} >> button[aid=\"ClickTargetButton\"]").Exit);
    }

    [Fact]
    public async Task Highlight_frames_every_match_until_cleared()
    {
        var shown = Run("highlight", Invoices, "--duration", "20000");
        Assert.Equal(0, shown.Exit);
        Assert.Matches(@"^highlighted 3 target\(s\) for 20000 ms \(h:\d+\)", shown.Out);

        var targets = new[] { "Rechnung 1001", "Rechnung 1002", "Rechnung 1003" }.Select(n => _app.BoundsOfName(n)).ToArray();
        var frames = await WaitForFramesAsync(3);
        foreach (var target in targets)
        {
            Assert.Contains(frames, f => f.X < target.X && f.Y < target.Y &&
                                         f.Right > target.X + target.Width && f.Bottom > target.Y + target.Height);
        }

        Assert.Equal(3, Overlays("Uix Highlight Label").Count);

        Assert.Equal(0, Run("highlight", "--clear").Exit);
        await WaitForFramesAsync(0);
        Assert.Empty(Overlays("Uix Highlight Label"));
    }

    [Fact]
    public async Task Highlight_ends_after_its_duration_and_is_replaced_by_the_next()
    {
        Assert.Equal(0, Run("highlight", Invoices, "--duration", "20000").Exit);
        await WaitForFramesAsync(3);

        // A newer highlight replaces the old one completely.
        var rect = Run("highlight", "--rect", "50,50,120,60", "--rect", "200,50,40,40", "--color", "#00C853", "--duration", "800");
        Assert.Equal(0, rect.Exit);
        var frames = await WaitForFramesAsync(2);
        Assert.Contains(frames, f => f.X < 50 && f.Y < 50 && f.Right > 170 && f.Bottom > 110);
        Assert.Empty(Overlays("Uix Highlight Label")); // rectangles have no label by default

        await WaitForFramesAsync(0, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Validate_with_highlight_and_element_targets()
    {
        var result = Run("validate", $"{Wpf} > button", "--highlight", "--json"); // not the 3 title-bar buttons
        Assert.Equal(0, result.Exit);
        using var doc = JsonDocument.Parse(result.Out);
        Assert.StartsWith("h:", doc.RootElement.GetProperty("highlightId").GetString());
        await WaitForFramesAsync(2);

        var id = doc.RootElement.GetProperty("matches")[0].GetProperty("elementId").GetString()!;
        var element = Run("highlight", "--element", id, "--label", "Hier", "--json");
        Assert.Equal(0, element.Exit);
        Assert.StartsWith("h:", JsonDocument.Parse(element.Out).RootElement.GetProperty("highlightId").GetString());
        await WaitForFramesAsync(1);
        Assert.Equal(0, Run("highlight", "--clear").Exit);
        await WaitForFramesAsync(0);
    }

    [Fact]
    public void Highlight_usage_errors()
    {
        Assert.Equal(2, Run("highlight", $"{Wpf} >> button[aid=\"Nope\"]").Exit);
        Assert.Equal(1, Run("highlight").Exit);
        Assert.Equal(1, Run("highlight", "window", "--rect", "1,2,3,4").Exit);
        Assert.Equal(1, Run("highlight", "--rect", "1,2,3").Exit);

        var color = Run("highlight", "--rect", "1,2,3,4", "--color", "red");
        Assert.Equal(1, color.Exit);
        Assert.Contains("InvalidParams: color 'red' is invalid", color.Err);

        var stale = Run("highlight", "--element", "e:999999");
        Assert.Equal(1, stale.Exit);
        Assert.Contains("ElementStale", stale.Err);
    }

    private static CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    public void Dispose()
    {
        Run("highlight", "--clear");
        _automation.Dispose();
        _app.Dispose();
        Run("stop");
    }

    /// <summary>Visible overlay windows of the daemon with this window title (frame: "Uix Highlight").</summary>
    private List<Rectangle> Overlays(string title) =>
        _automation.GetDesktop()
            .FindAllChildren(cf => cf.ByClassName("Uix.HighlightOverlay").And(cf.ByName(title)))
            .Select(e => e.BoundingRectangle)
            .ToList();

    private async Task<List<Rectangle>> WaitForFramesAsync(int count, TimeSpan? timeout = null)
    {
        List<Rectangle> frames = [];
        await Wait.UntilAsync(() => (frames = Overlays("Uix Highlight")).Count == count, timeout ?? TimeSpan.FromSeconds(3),
            $"expected {count} visible highlight frame(s)");
        return frames;
    }
}
