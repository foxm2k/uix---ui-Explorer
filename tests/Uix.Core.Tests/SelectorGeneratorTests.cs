using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>Generator (SPEC §5.5) against <see cref="FakeTree"/>, test-first.</summary>
public class SelectorGeneratorTests
{
    private const string WpfAnchor = "window[aid=\"MainWindow\", process=\"Uix.TestApp.Wpf.exe\"]";

    private readonly FakeNode _desktop = FakeTree.WithGeneratorCases();
    private readonly FakeDriver _driver;
    private readonly DriverRegistry _drivers;

    public SelectorGeneratorTests()
    {
        _driver = new FakeDriver(_desktop);
        _drivers = new DriverRegistry([_driver], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<GenerationResult> GenerateAsync(FakeNode target)
    {
        var result = await SelectorGenerator.GenerateAsync(target, _drivers, Ct);

        // Every generated selector (and alternative) must find exactly the target.
        foreach (var text in result.Alternatives.Prepend(result.Text))
        {
            var match = await SelectorMatcher.MatchAsync(SelectorParser.Parse(text).Ast!, _drivers, cancellationToken: Ct);
            Assert.True(match.Matches.Count == 1 && match.Matches[0] == target, $"'{text}' matched {match.Matches.Count} element(s)");
        }

        Assert.True(result.Unique);
        return result;
    }

    [Fact]
    public async Task Stable_aid_under_the_process_anchor()
    {
        var result = await GenerateAsync(_desktop.ByAid("ClickTargetButton"));
        Assert.Equal($"{WpfAnchor} > button[aid=\"ClickTargetButton\"]", result.Text);
        Assert.Equal(GenerationStrategy.Attributes, result.Strategy);
        Assert.Equal($"{WpfAnchor} > button[name=\"Click me\"]", result.Alternatives[0]);
        Assert.InRange(result.Alternatives.Count, 1, SelectorGenerator.MaxAlternatives);
    }

    [Fact]
    public async Task Model_reflects_the_generated_selection()
    {
        var result = await GenerateAsync(_desktop.ByAid("NewsletterCheckBox"));
        Assert.Equal($"{WpfAnchor} >> checkbox[aid=\"NewsletterCheckBox\"]", result.Text);
        Assert.Equal(["window", "group", "checkbox"], result.Model.Segments.Select(s => s.Role));
        Assert.Equal([true, false, true], result.Model.Segments.Select(s => s.Included));
        Assert.Equal(["aid", "process"], result.Model.Segments[0].Attributes.Where(a => a.Included).Select(a => a.Key));
        Assert.Contains(result.Model.Segments[0].Attributes, a => a is { Key: "name", Included: false }); // available, inactive
        Assert.Equal(result.Chain.Count, result.Model.Segments.Count);
        Assert.Same(_desktop.ByAid("NewsletterCheckBox"), result.Chain[^1]);
    }

    [Theory]
    [InlineData("Speichern")]  // GUID aid
    [InlineData("Drucken")]    // numeric aid
    public async Task Volatile_aid_falls_back_to_the_name(string name)
    {
        var result = await GenerateAsync(_desktop.ByName(name));
        Assert.Equal($"{WpfAnchor} >> button[name=\"{name}\"]", result.Text);
        Assert.DoesNotContain("aid=\"3f2504e0", result.Text);
        Assert.DoesNotContain("4711", string.Join(" ", result.Alternatives));
    }

    [Fact]
    public async Task Volatile_aid_gives_the_same_selector_after_a_restart()
    {
        var first = await GenerateAsync(_desktop.ByName("Speichern"));
        var restarted = FakeTree.WithGeneratorCases(volatileAid: Guid.NewGuid().ToString());
        var again = await SelectorGenerator.GenerateAsync(restarted.ByName("Speichern"), new DriverRegistry([new FakeDriver(restarted)], "uia"), Ct);
        Assert.Equal(first.Text, again.Text);
    }

    [Fact]
    public async Task Ambiguous_name_gets_the_nearest_stable_ancestor_as_intermediate_anchor()
    {
        var right = _desktop.ByAid("RightGroup").Children[0];
        var result = await GenerateAsync(right);
        Assert.Equal($"{WpfAnchor} >> group[aid=\"RightGroup\"] > button[name=\"Übernehmen\"]", result.Text);
        Assert.Equal(GenerationStrategy.IntermediateAnchor, result.Strategy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Identical_siblings_fall_back_to_nth(int index)
    {
        var button = _desktop.Descendants().Where(n => n.GetAttribute("name") == "Löschen").ElementAt(index);
        var result = await GenerateAsync(button);
        Assert.Equal($"{WpfAnchor} >> button[name=\"Löschen\"]:nth({index + 1})", result.Text);
        Assert.Equal(GenerationStrategy.Nth, result.Strategy);
    }

    [Fact]
    public async Task Role_alone_is_enough_when_it_is_unique_and_nothing_stable_exists()
    {
        // The notepad document has only a numeric aid and a class.
        var result = await GenerateAsync(_desktop.ByAid("15"));
        Assert.Equal("window[class=\"Notepad\", process=\"notepad.exe\"] > document[class=\"Edit\"]", result.Text);
    }

    [Fact]
    public async Task Top_level_window_is_its_own_anchor()
    {
        var result = await GenerateAsync(_desktop.ByAid("MainForm"));
        Assert.Equal("window[aid=\"MainForm\", process=\"Uix.TestApp.WinForms.exe\"]", result.Text);
    }

    [Fact]
    public async Task Two_windows_of_one_app_are_told_apart_by_title()
    {
        var second = new FakeNode("window", ("name", "b.txt - Editor"), ("process", "notepad.exe"), ("class", "Notepad")).Add(
            new FakeNode("document", ("aid", "15"), ("class", "Edit")));
        _desktop.Add(second);
        var result = await GenerateAsync(second.Children[0]);
        Assert.Equal("window[name=\"b.txt - Editor\", class=\"Notepad\", process=\"notepad.exe\"] > document[class=\"Edit\"]", result.Text);
    }

    [Fact]
    public async Task Identical_windows_fall_back_to_nth_on_the_anchor()
    {
        var copy = new FakeNode("window", ("name", "Unbenannt - Editor"), ("process", "notepad.exe"), ("class", "Notepad")).Add(
            new FakeNode("document", ("aid", "15"), ("class", "Edit")));
        _desktop.Add(copy);
        var result = await GenerateAsync(copy.Children[0]);
        Assert.Equal("window[class=\"Notepad\", process=\"notepad.exe\"]:nth(2) > document[class=\"Edit\"]", result.Text);
        Assert.Equal(GenerationStrategy.Nth, result.Strategy);
    }

    [Fact]
    public async Task Generation_stays_below_the_anchor_and_needs_few_driver_calls()
    {
        await GenerateAsync(_desktop.ByName("Rechnung 1003"));
        var calls = _driver.FindCalls.ToArray();
        // Root is only asked for its children (top-level windows), never searched deeply.
        Assert.DoesNotContain(calls, c => c.Context == _desktop && c.Combinator == Combinator.Descendant);
        // Prefix match + one candidate fetch + final validation (root + anchor), plus re-validation by the test helper.
        var generatorCalls = calls.Length - 2;
        Assert.InRange(generatorCalls, 1, 5);
    }

    [Fact]
    public async Task Root_cannot_be_addressed() =>
        await Assert.ThrowsAsync<UnaddressableElementException>(() => SelectorGenerator.GenerateAsync(_desktop, _drivers, Ct));

    [Fact]
    public async Task A_target_the_driver_never_returns_gets_no_invented_position()
    {
        // The driver hides the target from searches (e.g. not a control element, or its subtree timed out).
        var hidden = _desktop.ByAid("ClickTargetButton");
        var driver = new FakeDriver(_desktop) { Unresponsive = n => n == hidden.Parent };
        var result = await SelectorGenerator.GenerateAsync(hidden, new DriverRegistry([driver], "uia"), Ct);
        Assert.False(result.Unique);
        Assert.DoesNotContain(":nth(", result.Text);
    }

    [Fact]
    public async Task Weak_intermediate_keys_are_skipped()
    {
        // 12 panes with the same class: as an intermediate anchor this key would cost 12 searches and still not be unique.
        var window = new FakeNode("window", ("aid", "Weak"), ("process", "weak.exe"));
        for (var i = 0; i < 12; i++)
        {
            window.Add(new FakeNode("pane", ("class", "ScrollViewer")).Add(new FakeNode("button", ("name", "Go"))));
        }

        _desktop.Add(window);
        var result = await GenerateAsync(window.Children[5].Children[0]);
        Assert.Equal("window[aid=\"Weak\", process=\"weak.exe\"] >> button[name=\"Go\"]:nth(6)", result.Text);
    }

    [Fact]
    public async Task Cancellation_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelectorGenerator.GenerateAsync(_desktop.ByAid("ClickTargetButton"), _drivers, cts.Token));
    }

    [Fact]
    public async Task Every_element_of_the_fake_desktop_gets_a_unique_selector()
    {
        foreach (var node in _desktop.Descendants())
        {
            var result = await SelectorGenerator.GenerateAsync(node, _drivers, Ct);
            Assert.True(result.Unique, $"{node}: '{result.Text}'");
        }
    }

    [Fact]
    public async Task StopAfter_limits_the_matches_and_the_driver_calls()
    {
        var ast = SelectorParser.Parse(">> list > listitem").Ast!;
        var all = await SelectorMatcher.MatchAsync(ast, _drivers, cancellationToken: Ct);
        var before = _driver.FindCount;
        var two = await SelectorMatcher.MatchAsync(ast, _drivers, MatchOptions.Default with { StopAfter = 2 }, Ct);
        Assert.Equal(2, _driver.FindCount - before); // root, then only the first list: it already has 2 items
        Assert.True(all.Matches.Count > 5);
        Assert.Equal(all.Matches.Take(2), two.Matches);
    }
}
