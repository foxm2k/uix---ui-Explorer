using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// The UIA generator profile (UWP frame/content anchor) against a deterministic <see cref="FakeTree"/>: a calculator started
/// in the background has no UIA content, so the live test cannot cover this (CLAUDE.md, known pitfalls).
/// </summary>
public class UiaGeneratorProfileTests
{
    private const string Frame = "window[class=\"ApplicationFrameWindow\"]";
    private const string Content = "window[class=\"Windows.UI.Core.CoreWindow\", process=\"CalculatorApp.exe\"]";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeNode Desktop, DriverRegistry Drivers) Uwp(int instances = 1)
    {
        var desktop = FakeTree.WithUwpCalculator(instances);
        return (desktop, new DriverRegistry([new FakeDriver(desktop, vocabulary: UiaVocabulary.Instance, generation: UiaVocabulary.Generation)], "uia"));
    }

    private static async Task<GenerationResult> GenerateAsync(FakeNode target, DriverRegistry drivers)
    {
        var result = await SelectorGenerator.GenerateAsync(target, drivers, Ct);
        var match = await SelectorMatcher.MatchAsync(SelectorParser.Parse(result.Text).Ast!, drivers, cancellationToken: Ct);
        Assert.True(result.Unique && match.Matches.Count == 1 && match.Matches[0] == target, $"'{result.Text}' matched {match.Matches.Count}");
        return result;
    }

    [Fact]
    public async Task Uwp_anchor_is_the_app_content_window_below_the_frame()
    {
        var (desktop, drivers) = Uwp();
        var result = await GenerateAsync(desktop.ByAid("num7Button"), drivers);
        Assert.Equal($"{Frame} > {Content} >> button[aid=\"num7Button\"]", result.Text);

        // The frame keeps only its class; process and title of the frame are available in the model but not used.
        var frame = result.Model.Segments[0];
        Assert.True(frame.Included);
        Assert.Equal(["class"], frame.Attributes.Where(a => a.Included).Select(a => a.Key));
        Assert.Contains(frame.Attributes, a => a is { Key: "process", Value: "ApplicationFrameHost.exe", Included: false });
    }

    [Fact]
    public async Task Frame_elements_outside_the_content_keep_the_top_level_anchor()
    {
        var (desktop, drivers) = Uwp();
        var result = await GenerateAsync(desktop.ByAid("Close"), drivers);
        Assert.Equal("window[class=\"ApplicationFrameWindow\", process=\"ApplicationFrameHost.exe\"] >> button[aid=\"Close\"]", result.Text);
    }

    [Fact]
    public async Task The_content_window_itself()
    {
        var (desktop, drivers) = Uwp();
        var content = desktop.Descendants().Single(n => n.GetAttribute("process") == "CalculatorApp.exe" && n.Role == "window");
        Assert.Equal($"{Frame} > {Content}", (await GenerateAsync(content, drivers)).Text);
    }

    [Fact]
    public async Task Two_identical_instances_are_told_apart_by_position()
    {
        var (desktop, drivers) = Uwp(instances: 2);
        var second = desktop.Descendants().Where(n => n.GetAttribute("aid") == "num7Button").ElementAt(1);
        var result = await GenerateAsync(second, drivers);
        // Unique inside its own window: only the frame/content get a position, not the button.
        Assert.Equal($"{Frame}:nth(2) > {Content}:nth(1) >> button[aid=\"num7Button\"]", result.Text);
        Assert.Equal(GenerationStrategy.Nth, result.Strategy);
    }

    [Theory]
    [InlineData("aid", "ListViewItem-0", true)]
    [InlineData("aid", "treeviewitem-12", true)]
    [InlineData("name", "ListViewItem-0", false)]
    [InlineData("aid", "num7Button", false)]
    [InlineData("class", "WindowsForms10.Window.8.app.0.141b42a_r6_ad1", true)]
    public void Uia_volatile_rule(string key, string value, bool expected) =>
        Assert.Equal(expected, UiaVocabulary.Generation.IsVolatile(key, value));

    [Theory]
    [InlineData("notepad.exe", 0)]
    [InlineData("ApplicationFrameHost.exe", 1)]
    [InlineData("applicationframehost.EXE", 1)]
    public void Anchor_rule(string topLevelProcess, int expected)
    {
        var chain = new INode[]
        {
            new FakeNode("window", ("process", topLevelProcess)),
            new FakeNode("window", ("process", "CalculatorApp.exe")),
            new FakeNode("button", ("process", "CalculatorApp.exe")),
        };
        Assert.Equal(expected, UiaVocabulary.FindUwpAnchor(chain));
    }
}
