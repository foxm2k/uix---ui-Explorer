using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>Matcher semantics (SPEC §5.5) against <see cref="FakeTree"/>.</summary>
public class SelectorMatcherTests
{
    private readonly FakeNode _desktop = FakeTree.Desktop();
    private readonly FakeDriver _driver;
    private readonly DriverRegistry _drivers;

    public SelectorMatcherTests()
    {
        _driver = new FakeDriver(_desktop);
        _drivers = new DriverRegistry([_driver], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<MatchResult> MatchAsync(string text, MatchOptions? options = null, CancellationToken? ct = null)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, options, ct ?? Ct);
    }

    private async Task<string[]> NamesAsync(string text) =>
        (await MatchAsync(text)).Matches.Select(n => n.GetAttribute("name") ?? n.GetAttribute("aid") ?? n.Role).ToArray();

    [Fact]
    public async Task Spec_example_process_and_aid()
    {
        var result = await MatchAsync("window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]");
        Assert.Same(_desktop.ByAid("ClickTargetButton"), Assert.Single(result.Matches));
        Assert.Equal([1, 1], result.SegmentCandidates);
    }

    [Fact]
    public async Task Spec_example_suffix_and_document() =>
        Assert.Equal(["15"], await NamesAsync("window[process=\"notepad.exe\", name$=\" - Editor\"] >> document"));

    [Fact]
    public async Task Spec_example_regex_and_nth()
    {
        Assert.Equal(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003"],
            await NamesAsync("window[aid=\"MainWindow\"] >> listitem[name=~\"^Rechnung \\d+$\"]"));
        Assert.Equal(["Rechnung 1001"], await NamesAsync("window[aid=\"MainWindow\"] >> listitem[name=~\"^Rechnung \\d+$\"]:nth(1)"));
        Assert.Equal(["Rechnung 1003"], await NamesAsync("window[aid=\"MainWindow\"] >> listitem[name=~\"^Rechnung \\d+$\"]:nth(3)"));
        Assert.Empty(await NamesAsync("window[aid=\"MainWindow\"] >> listitem[name=~\"^Rechnung \\d+$\"]:nth(4)"));
    }

    [Fact]
    public async Task Spec_example_case_insensitive_flag()
    {
        Assert.Equal(["Rechnungen"], await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name=\"RECHNUNGEN\" i]"));
        Assert.Empty(await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name=\"RECHNUNGEN\"]"));
    }

    [Fact]
    public async Task First_segment_without_leading_descendant_only_matches_top_level()
    {
        Assert.Empty(await NamesAsync("button"));
        Assert.Equal(3, (await MatchAsync("window")).Matches.Count);
        Assert.Equal(["Click me", "UI 10 s einfrieren", "OK", "Click me"], await NamesAsync(">> button"));
    }

    [Fact]
    public async Task Child_combinator_only_matches_direct_children()
    {
        Assert.Equal(["Click me", "UI 10 s einfrieren"], await NamesAsync("window[aid=\"MainWindow\"] > button"));
        Assert.Empty(await NamesAsync("window[aid=\"MainWindow\"] > checkbox"));
        Assert.Equal(["Subscribe to newsletter"], await NamesAsync("window[aid=\"MainWindow\"] > group > checkbox"));
        Assert.Equal(["Rechnungen", "Gutschriften"], await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name=\"Dokumente\"] > treeitem"));
    }

    [Theory]
    [InlineData("name=\"OK\"", new[] { "OK" })]
    [InlineData("name!=\"OK\"", new[] { "Click me", "UI 10 s einfrieren", "Click me" })]
    [InlineData("name*=\"einfrier\"", new[] { "UI 10 s einfrieren" })]
    [InlineData("name^=\"Click\"", new[] { "Click me", "Click me" })]
    [InlineData("name$=\" me\"", new[] { "Click me", "Click me" })]
    [InlineData("name=~\"^(OK|UI)\"", new[] { "UI 10 s einfrieren", "OK" })]
    [InlineData("name*=\"CLICK\" i", new[] { "Click me", "Click me" })]
    [InlineData("name=~\"^click\" i", new[] { "Click me", "Click me" })]
    [InlineData("name^=\"click\"", new string[0])]
    public async Task Operators(string filter, string[] expected) =>
        Assert.Equal(expected, await NamesAsync($">> button[{filter}]"));

    [Fact]
    public async Task Absent_attributes_compare_as_empty_string()
    {
        // The two text children of WPF list items / buttons have no aid.
        Assert.Contains("Name:", await NamesAsync("window[aid=\"MainWindow\"] >> text[aid=\"\"]"));
        Assert.DoesNotContain("Clicks: 0", await NamesAsync("window[aid=\"MainWindow\"] >> text[aid=\"\"]"));
        Assert.Contains("Name:", await NamesAsync("window[aid=\"MainWindow\"] >> text[aid!=\"IntroText\"]"));
        Assert.Empty(await NamesAsync("window[aid=\"MainWindow\"] >> text[aid^=\"x\"]"));
        Assert.Equal(["Rechnungen"], await NamesAsync(">> treeitem[aid=\"\", name=\"Rechnungen\"]"));
    }

    [Fact]
    public async Task All_filters_of_a_segment_must_hold()
    {
        Assert.Equal(["Click me"], await NamesAsync(">> button[name=\"Click me\", fw=\"WPF\"]"));
        Assert.Empty(await NamesAsync(">> button[name=\"Click me\", fw=\"WinForm\"]"));
    }

    [Fact]
    public async Task Roles_and_keys_compare_case_insensitively()
    {
        Assert.Equal(["Click me"], await NamesAsync("WINDOW[PROCESS=\"Uix.TestApp.Wpf.exe\"] >> Button[AID=\"ClickTargetButton\"]"));
    }

    [Fact]
    public async Task Any_role()
    {
        var result = await MatchAsync("window[aid=\"MainWindow\"] > *");
        Assert.Equal(_desktop.ByAid("MainWindow").Children.Count, result.Matches.Count);
        Assert.Equal(["Click me"], await NamesAsync(">> *[aid=\"ClickTargetButton\"]"));
    }

    [Fact]
    public async Task Candidates_are_deduplicated_across_contexts()
    {
        // OuterPane and InnerPane both see the button as a descendant.
        var result = await MatchAsync("window[process=\"notepad.exe\"] >> pane >> button");
        Assert.Equal(["Click me"], result.Matches.Select(n => n.GetAttribute("name")));
        Assert.Equal([1, 2, 1], result.SegmentCandidates);
    }

    /// <summary>S8: a context inside another context is not searched again by <c>&gt;&gt;</c> (its descendants are covered).</summary>
    [Fact]
    public async Task Nested_descendant_contexts_are_searched_once()
    {
        var result = await MatchAsync("window[process=\"notepad.exe\"] >> pane >> button");
        Assert.Equal(["Click me"], result.Matches.Select(n => n.GetAttribute("name")));
        Assert.Equal([1, 2, 1], result.SegmentCandidates);
        Assert.Equal(["OuterPane"], SearchedContexts("button"));
    }

    [Fact]
    public async Task Without_nesting_information_every_context_is_searched()
    {
        _driver.ReportNesting = false;
        var result = await MatchAsync("window[process=\"notepad.exe\"] >> pane >> button");
        Assert.Equal(["Click me"], result.Matches.Select(n => n.GetAttribute("name")));
        Assert.Equal(["OuterPane", "InnerPane"], SearchedContexts("button"));
    }

    [Fact]
    public async Task Nth_still_searches_nested_contexts_because_the_position_is_per_context()
    {
        var root = Nested(out _);
        var drivers = new DriverRegistry([new FakeDriver(root)], "uia");
        var analysis = SelectorEngine.Analyze(">> pane >> button:nth(1)", drivers);
        var result = await SelectorMatcher.MatchAsync(analysis.Ast!, drivers, cancellationToken: Ct);

        // Outer: first button is b0 (inside Inner); Inner: b0 as well (de-duplicated); Deep: b1; Side: b3.
        Assert.Equal(["b0", "b1", "b3"], result.Matches.Select(n => n.GetAttribute("aid")));
    }

    /// <summary>S8: matches of <c>&gt;&gt;</c> over nested contexts are in strict document order.</summary>
    [Fact]
    public async Task Descendant_matches_over_nested_contexts_are_in_document_order()
    {
        var root = Nested(out var all);
        var driver = new FakeDriver(root);
        var drivers = new DriverRegistry([driver], "uia");
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane >> button", drivers).Ast!, drivers, cancellationToken: Ct);

        Assert.Equal(DocumentOrder(all, "button"), result.Matches.Select(n => n.GetAttribute("aid")));
        Assert.Equal(["Outer", "Side"], driver.FindCalls.Where(c => c.Segment.Role == "button").Select(c => c.Context.GetAttribute("aid")));
    }

    /// <summary>S8: children (<c>&gt;</c>) of nested contexts land at their document position inside the outer context.</summary>
    [Fact]
    public async Task Child_matches_of_nested_contexts_are_in_document_order()
    {
        var root = Nested(out var all);
        var driver = new FakeDriver(root);
        var drivers = new DriverRegistry([driver], "uia");
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane > button", drivers).Ast!, drivers, cancellationToken: Ct);

        // Per context these would be Outer [b2], Inner [b0], Deep [b1], Side [b3]; in document order b0, b1, b2, b3.
        Assert.Equal(["b0", "b1", "b2", "b3"], result.Matches.Select(n => n.GetAttribute("aid")));
        Assert.Equal(DocumentOrder(all, "button"), result.Matches.Select(n => n.GetAttribute("aid")));
        Assert.Equal(2, driver.PathCount); // anchors of the two nested contexts only
    }

    [Fact]
    public async Task Nesting_is_carried_over_several_segments()
    {
        var root = Nested(out var all);
        var driver = new FakeDriver(root);
        var drivers = new DriverRegistry([driver], "uia");

        // ">> pane > *" = g, b0, Deep, b1, b2, b3 in document order, where b0 and Deep lie in g and b1 in Deep;
        // the final ">>" therefore searches only the outermost contexts g, b2 and b3.
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane > * >> button", drivers).Ast!, drivers, cancellationToken: Ct);
        Assert.Equal([4, 6, 2], result.SegmentCandidates);
        Assert.Equal(["b0", "b1"], result.Matches.Select(n => n.GetAttribute("aid")));
        Assert.Equal(["g", "b2", "b3"], driver.FindCalls.Where(c => c.Segment.Role == "button").Select(c => c.Context.GetAttribute("aid")));
    }

    /// <summary>Review S8: a nested context whose path cannot be read (vanished, hung) does not fail the selector.</summary>
    [Fact]
    public async Task Unreadable_anchor_falls_back_to_after_the_container()
    {
        var root = Nested(out _);
        var driver = new FakeDriver(root) { PathFailure = n => n.GetAttribute("aid") == "Inner" ? new TimeoutException("hung") : null };
        var drivers = new DriverRegistry([driver], "uia");
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane > button", drivers).Ast!, drivers, cancellationToken: Ct);

        // Inner's children (b0, and Deep's b1 inside it) come after Outer's own children instead of at their position.
        Assert.Equal(["b2", "b0", "b1", "b3"], result.Matches.Select(n => n.GetAttribute("aid")));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public async Task Anchors_are_only_resolved_while_more_matches_are_needed()
    {
        var root = Nested(out _);
        var driver = new FakeDriver(root);
        var drivers = new DriverRegistry([driver], "uia");
        await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane > *", drivers).Ast!, drivers,
            MatchOptions.Default with { StopAfter = 1 }, Ct);
        Assert.True(driver.PathCount <= 1, $"{driver.PathCount} path lookups");
    }

    [Fact]
    public async Task Stop_after_ends_the_search_of_nested_children_early()
    {
        var root = Nested(out _);
        var drivers = new DriverRegistry([new FakeDriver(root)], "uia");
        var result = await SelectorMatcher.MatchAsync(SelectorEngine.Analyze(">> pane > button", drivers).Ast!, drivers,
            MatchOptions.Default with { StopAfter = 2 }, Ct);
        Assert.Equal(["b0", "b1"], result.Matches.Select(n => n.GetAttribute("aid")));
    }

    /// <summary>
    /// desktop > window > Outer(pane) > [ group > Inner(pane) > [ b0, Deep(pane) > [ b1 ] ], b2 ], Side(pane) > [ b3 ].
    /// Inner is nested in Outer below a group (its anchor), Deep directly in Inner.
    /// </summary>
    private static FakeNode Nested(out FakeNode[] all)
    {
        var deep = new FakeNode("pane", ("aid", "Deep")).Add(new FakeNode("button", ("aid", "b1")));
        var inner = new FakeNode("pane", ("aid", "Inner")).Add(new FakeNode("button", ("aid", "b0")), deep);
        var outer = new FakeNode("pane", ("aid", "Outer")).Add(new FakeNode("group", ("aid", "g")).Add(inner), new FakeNode("button", ("aid", "b2")));
        var side = new FakeNode("pane", ("aid", "Side")).Add(new FakeNode("button", ("aid", "b3")));
        var root = new FakeNode("pane", ("name", "Desktop")).Add(new FakeNode("window", ("aid", "W")).Add(outer, side));
        all = [.. root.Descendants()];
        return root;
    }

    private static string?[] DocumentOrder(FakeNode[] all, string role) => all.Where(n => n.Role == role).Select(n => n.GetAttribute("aid")).ToArray();

    private string?[] SearchedContexts(string role) =>
        _driver.FindCalls.Where(c => c.Segment.Role == role).Select(c => c.Context.GetAttribute("aid")).ToArray();

    [Fact]
    public async Task Nth_applies_per_context_in_document_order()
    {
        // Each list is its own context: the first item of every list under both TestApp windows.
        Assert.Equal(["Rechnung 1001", "Zeile 001", "Rechnung 1001"], await NamesAsync(">> list > listitem:nth(1)"));
        Assert.Equal(["Rechnung 1002", "Zeile 002", "Rechnung 1002"], await NamesAsync(">> list > listitem:nth(2)"));
        Assert.Equal(["Uix TestApp (WinForms)"], await NamesAsync("window:nth(2)"));
    }

    [Fact]
    public async Task Evaluation_stops_when_a_segment_has_no_candidates()
    {
        var result = await MatchAsync("window[aid=\"Nope\"] >> button >> text");
        Assert.Empty(result.Matches);
        Assert.Equal([0, 0, 0], result.SegmentCandidates);
        Assert.Single(_driver.FindCalls); // only the desktop was asked
    }

    [Fact]
    public async Task Unresponsive_contexts_are_skipped_with_a_warning()
    {
        _driver.Unresponsive = n => n.GetAttribute("aid") == "MainWindow";
        var result = await MatchAsync("window >> button");
        Assert.Equal(["OK", "Click me"], result.Matches.Select(n => n.GetAttribute("name")));
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.PartialResult), (warning.Severity, warning.Code));
        Assert.Contains("window 'Uix TestApp (WPF)'", warning.Message);
        Assert.Equal(new TextSpan(10, 16), warning.Span);
    }

    [Fact]
    public async Task Unicode_values_match()
    {
        Assert.Equal(["Ümlaut-Eintrag äöü ß"], await NamesAsync(">> listitem[name*=\"äöü ß\"]"));
        Assert.Equal(["Ümlaut-Eintrag äöü ß"], await NamesAsync(">> listitem[name^=\"üMLAUT\" i]"));
    }

    [Fact]
    public async Task Driver_supersets_are_filtered_by_the_engine()
    {
        // The fake driver ignores every filter (returns all descendants): the engine must still be exact.
        var result = await MatchAsync(">> edit[aid=\"NameTextBox\"]");
        Assert.Equal("NameTextBox", Assert.Single(result.Matches).GetAttribute("aid"));
        var call = Assert.Single(_driver.FindCalls);
        Assert.Equal(Combinator.Descendant, call.Combinator);
        Assert.Equal("edit", call.Segment.Role);
    }

    [Fact]
    public async Task Catastrophic_regex_is_bounded_by_the_match_timeout()
    {
        // 40 elements whose names make ^(a+)+$ backtrack exponentially.
        var window = new FakeNode("window", ("aid", "Regex"));
        for (var i = 0; i < 40; i++)
        {
            window.Add(new FakeNode("text", ("name", new string('a', 40) + "!")));
        }

        window.Add(new FakeNode("text", ("name", "aaaa")));
        _desktop.Add(window);

        var sw = Stopwatch.StartNew();
        var result = await MatchAsync("window[aid=\"Regex\"] > text[name=~\"^(a+)+$\"]", new MatchOptions(TimeSpan.FromMilliseconds(100)));
        sw.Stop();

        // After the first timeout the filter is treated as "no match" for the rest of the evaluation.
        Assert.Empty(result.Matches);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.RegexTimeout), (warning.Severity, warning.Code));
        Assert.Contains("100 ms", warning.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public void Default_regex_timeout_is_200_ms() =>
        Assert.Equal(TimeSpan.FromMilliseconds(200), MatchOptions.Default.RegexTimeout);

    [Fact]
    public async Task Cancellation_stops_the_evaluation()
    {
        using var cts = new CancellationTokenSource();
        _driver.BeforeFind = async (_, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MatchAsync(">> button", ct: cts.Token));
    }

    [Fact]
    public async Task Switching_tech_is_rejected_by_the_matcher_too()
    {
        var two = new DriverRegistry([_driver, new FakeDriver(_desktop, "cdp")], "uia");
        var ast = SelectorParser.Parse("window >> cdp::button").Ast!;
        await Assert.ThrowsAsync<NotSupportedException>(() => SelectorMatcher.MatchAsync(ast, two, cancellationToken: Ct));
    }
}
