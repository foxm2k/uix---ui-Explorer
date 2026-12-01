using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>Spatial anchor pseudo-classes (SPEC-PHASE2 §4.1/§4.3) against <see cref="FakeTree.WithForm"/>.</summary>
public class SpatialSelectorTests
{
    private const string Form = "window[aid=\"FormWindow\"]";

    private readonly FakeNode _desktop = FakeTree.WithForm();
    private readonly DriverRegistry _drivers;

    public SpatialSelectorTests()
    {
        _drivers = new DriverRegistry([new FakeDriver(_desktop)], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeNode FormWindow => _desktop.ByAid("FormWindow");

    private static Segment Last(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.True(result.Success, $"'{text}': {result.Error?.Message}");
        return result.Ast!.Steps[^1].Segment;
    }

    private static SelectorDiagnostic Fails(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.False(result.Success, $"'{text}' should not parse");
        Assert.Equal(DiagnosticCodes.SyntaxError, result.Error!.Code);
        Assert.NotEmpty(result.Error.Expected ?? []);
        return result.Error;
    }

    private string Canonical(string text)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Canonical is not null, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return analysis.Canonical!;
    }

    private async Task<MatchResult> MatchAsync(string text)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, cancellationToken: Ct);
    }

    private async Task<FakeNode[]> NodesAsync(string text) => (await MatchAsync(text)).Matches.Cast<FakeNode>().ToArray();

    /// <summary>The edit in the same row as the label <paramref name="label"/> (the next sibling).</summary>
    private FakeNode EditNextTo(string label)
    {
        var text = FormWindow.ByName(label);
        var siblings = text.Parent!.Children;
        return siblings[siblings.ToList().IndexOf(text) + 1];
    }

    // ----- parser -----------------------------------------------------------------------------------------------

    [Fact]
    public void Right_of_with_a_descendant_anchor()
    {
        const string text = "edit:right-of(text[name=\"Vorname:\"])";
        var segment = Last(text);
        var pseudo = Assert.Single(segment.Anchors);
        Assert.Equal(SpatialRelation.RightOf, pseudo.Relation);
        Assert.Null(pseudo.MaxDistance);
        var anchor = Assert.Single(pseudo.Anchor!.Steps);
        Assert.Equal((Combinator.Descendant, "text"), (anchor.Combinator, anchor.Segment.Role));
        Assert.Equal("text[name=\"Vorname:\"]", text[pseudo.AnchorSpan.Start..pseudo.AnchorSpan.End]);
        Assert.Equal(":right-of(text[name=\"Vorname:\"])", text[pseudo.Span.Start..pseudo.Span.End]);
        Assert.Equal(new TextSpan(0, text.Length), segment.Span);
        Assert.Null(segment.Nth);
    }

    [Fact]
    public void Near_with_a_child_anchor_and_max_distance()
    {
        var pseudo = Assert.Single(Last("checkbox:near(> text[aid=\"ProxyHint\"], 40)").Anchors);
        Assert.Equal((SpatialRelation.Near, 40), (pseudo.Relation, pseudo.MaxDistance));
        Assert.Equal(Combinator.Child, pseudo.Anchor!.Steps[0].Combinator);
    }

    [Fact]
    public void Several_pseudo_classes_keep_their_order_and_come_before_nth()
    {
        var segment = Last("window >> edit[class=\"TextBox\"]:below(text[name=\"a\"]):right-of(group > text):left-of(>> button, 300):nth(2)");
        Assert.Equal([SpatialRelation.Below, SpatialRelation.RightOf, SpatialRelation.LeftOf], segment.Anchors.Select(a => a.Relation));
        Assert.Equal(2, segment.Anchors[1].Anchor!.Steps.Count);
        Assert.Equal(300, segment.Anchors[2].MaxDistance);
        Assert.Equal(2, segment.Nth);
        Assert.Single(segment.Filters);
    }

    [Theory]
    [InlineData("edit:right-of( >> text[name=\"x\"] , 5 )", 5)]
    [InlineData("edit:above(\ttext )", null)]
    [InlineData("edit:below(text:nth(2))", null)]
    public void Whitespace_inside_the_parentheses_is_allowed(string text, int? maxDistance) =>
        Assert.Equal(maxDistance, Assert.Single(Last(text).Anchors).MaxDistance);

    [Theory]
    [InlineData("edit:nth(1):right-of(text)", 11)] // anchors before :nth
    [InlineData("edit:rightof(text)", 4)]
    [InlineData("edit:right(text)", 4)]
    [InlineData("edit:right-of text", 13)]
    [InlineData("edit:right-of()", 14)]
    [InlineData("edit:right-of(text", 18)]
    [InlineData("edit:right-of(text button)", 19)]
    [InlineData("edit:near(text, 0)", 16)]
    [InlineData("edit:near(text,)", 15)]
    [InlineData("edit:near(text, -3)", 16)]
    [InlineData("edit:right-of(text:below(pane))", 18)]
    [InlineData("edit:right-of(text), button", 19)]
    public void Syntax_errors_report_their_position(string text, int start) => Assert.Equal(start, Fails(text).Span.Start);

    [Fact]
    public void Errors_name_the_relations_and_nested_anchors()
    {
        var unknown = Fails("edit:rightof(text)");
        Assert.Contains("':right-of('", unknown.Expected!);
        Assert.Contains("':nth('", unknown.Expected!);
        Assert.Contains("Unknown pseudo-class ':rightof'", unknown.Message);

        Assert.Contains("cannot be nested", Fails("edit:right-of(text:below(pane))").Message);
        Assert.Contains("between 1 and", Fails("edit:near(text, 0)").Message);
        Assert.Contains("'>'", Fails("edit:nth(1):right-of(text)").Expected!);
    }

    [Theory]
    [InlineData("uia:button", 3)]
    [InlineData("listitem:first", 8)]
    [InlineData("listitem:", 8)]
    public void The_v1_tech_typo_errors_stay(string text, int start) => Assert.Equal(start, Fails(text).Span.Start);

    // ----- canonical form ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("EDIT:right-of(>> TEXT[NAME=\"x\"])", "edit:right-of(text[name=\"x\"])")]
    [InlineData("checkbox:near( > text[aid=\"h\"] ,40 )", "checkbox:near(> text[aid=\"h\"], 40)")]
    [InlineData("edit:right-of(uia::text)", "edit:right-of(text)")]
    [InlineData("edit:below(group[aid=\"g\"]>text:nth( 1 ))", "edit:below(group[aid=\"g\"] > text:nth(1))")]
    [InlineData("window>>edit:above(text):left-of(button, 7):nth(3)", "window >> edit:above(text):left-of(button, 7):nth(3)")]
    [InlineData("edit:right-of(text[name~=\"Vornme\" 0.7, aid=\"x\"])", "edit:right-of(text[aid=\"x\", name~=\"Vornme\" 0.7])")]
    public void Canonical_form(string input, string expected) => Assert.Equal(expected, Canonical(input));

    [Fact]
    public void Formatter_writes_the_raw_anchor_text_of_an_unparsed_pseudo()
    {
        var pseudo = new SpatialPseudo(SpatialRelation.Below, null, 12, default, default, " text[ ");
        var ast = new SelectorAst([new Step(Combinator.Child, new Segment(null, "edit", [], null, default, default, Spatial: [pseudo]))]);
        Assert.Equal("edit:below(text[, 12)", SelectorFormatter.Format(ast, _drivers));
    }

    // ----- checker ----------------------------------------------------------------------------------------------

    [Fact]
    public void Anchor_segments_are_checked_like_others_with_positions_in_the_text()
    {
        const string text = "edit:right-of(text[label=\"x\", name=~\"(\"]):below(gadget)";
        var diagnostics = SelectorEngine.Analyze(text, _drivers).Diagnostics;
        Assert.Equal([DiagnosticCodes.UnknownKey, DiagnosticCodes.InvalidRegex, DiagnosticCodes.UnknownRole], diagnostics.Select(d => d.Code));
        Assert.Equal("label", text[diagnostics[0].Span.Start..diagnostics[0].Span.End]);
        Assert.Equal("gadget", text[diagnostics[2].Span.Start..diagnostics[2].Span.End]);
    }

    // ----- matcher ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Vorname:")]
    [InlineData("Nachname:")]
    [InlineData("IBAN:")]
    public async Task Right_of_finds_the_unnamed_edit_next_to_its_label(string label)
    {
        var result = await MatchAsync($"{Form} >> edit:right-of(text[name=\"{label}\"])");
        Assert.Same(EditNextTo(label), Assert.Single(result.Matches));
        Assert.Empty(result.Diagnostics);
        Assert.Equal([[], [1]], result.AnchorCounts!.Select(c => c.ToArray()));
    }

    [Fact]
    public async Task Matches_are_ordered_by_distance_and_nth_picks_the_n_nearest()
    {
        var iban = EditNextTo("IBAN:");
        var check = FormWindow.ByName("Prüfen");
        Assert.Equal([iban, check], await NodesAsync($"{Form} >> *:right-of(text[name=\"IBAN:\"])")); // group and window contain the label
        Assert.Equal([check], await NodesAsync($"{Form} >> *:right-of(text[name=\"IBAN:\"]):nth(2)"));
        Assert.Equal([check], await NodesAsync($"{Form} >> button:right-of(text[name=\"IBAN:\"])"));
    }

    [Fact]
    public async Task Below_and_max_distance()
    {
        var comment = EditNextTo("Kommentar:");
        Assert.Equal([comment], await NodesAsync($"{Form} >> edit:below(text[name=\"Kommentar:\"])"));
        // Below "Vorname:" with horizontal overlap is only the comment box (the row edits start right of the label).
        Assert.Equal([comment], await NodesAsync($"{Form} >> edit:below(text[name=\"Vorname:\"])"));
        Assert.Empty(await NodesAsync($"{Form} >> edit:below(text[name=\"Vorname:\"], 50)"));
    }

    [Fact]
    public async Task Near_uses_the_gap_between_the_rectangles_with_a_default_of_100_px()
    {
        var checkbox = FormWindow.Descendants().Single(n => n.Role == "checkbox");
        Assert.Equal([checkbox], await NodesAsync("window >> group[aid=\"CommentGroup\"] > checkbox:near(> text[aid=\"ProxyHint\"])"));
        Assert.Empty(await NodesAsync("window >> group[aid=\"CommentGroup\"] > checkbox:near(> text[aid=\"ProxyHint\"], 2)"));
        Assert.Equal([checkbox], await NodesAsync("window >> group[aid=\"CommentGroup\"] > checkbox:near(> text[aid=\"ProxyHint\"], 5)"));
        // The candidate itself is never its own anchor.
        Assert.Equal(["Nachname:"], (await NodesAsync($"{Form} >> text:near(text[name=\"Vorname:\"], 15)")).Select(n => n.GetAttribute("name")));
    }

    [Fact]
    public async Task Pseudo_classes_are_and_combined()
    {
        Assert.Equal([EditNextTo("IBAN:")],
            await NodesAsync($"{Form} >> edit:right-of(text[name=\"IBAN:\"]):left-of(button[name=\"Prüfen\"])"));
        Assert.Empty(await NodesAsync($"{Form} >> edit:right-of(text[name=\"Vorname:\"]):left-of(button[name=\"Prüfen\"])"));
    }

    [Fact]
    public async Task Anchors_are_evaluated_per_context_and_counted_over_all()
    {
        // Two groups as contexts; "> text" runs per group (4 labels, 2 texts) and the counts add up.
        var result = await MatchAsync($"{Form} >> group > edit:right-of(> text)");
        Assert.Equal([EditNextTo("Vorname:"), EditNextTo("Nachname:"), EditNextTo("IBAN:"), EditNextTo("Benutzername:")], result.Matches);
        Assert.Equal([1, 2, 4], result.SegmentCandidates);
        Assert.Equal(6, result.AnchorCounts![2][0]); // 4 labels in the person group + 2 texts in the comment group
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.AmbiguousAnchor, warning.Code);
        Assert.Contains("matches 4 elements", warning.Message);
    }

    [Fact]
    public async Task Anchor_not_found_is_a_warning_and_the_segment_has_no_matches()
    {
        const string text = Form + " >> checkbox:near(> text[aid=\"ProxyHint\"])"; // the hint is not a child of the window
        var result = await MatchAsync(text);
        Assert.Empty(result.Matches);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.AnchorNotFound), (warning.Severity, warning.Code));
        Assert.Equal("> text[aid=\"ProxyHint\"]", text[warning.Span.Start..warning.Span.End]);
    }

    [Fact]
    public async Task Elements_without_bounds_or_offscreen_take_no_part()
    {
        var person = FormWindow.ByAid("PersonGroup");
        person.Add(
            new FakeNode("edit", ("class", "TextBox")).At(320, 20, 50, 20).Also(n => n.IsOffscreen = true),
            new FakeNode("edit", ("class", "TextBox"))); // no rectangle at all
        var result = await MatchAsync($"{Form} >> edit:right-of(text[name=\"Vorname:\"])");
        Assert.Same(EditNextTo("Vorname:"), Assert.Single(result.Matches));
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MissingBounds, warning.Code);
        Assert.StartsWith("2 element(s)", warning.Message);

        // An offscreen anchor is no anchor.
        FormWindow.ByName("IBAN:").IsOffscreen = true;
        Assert.Empty(await NodesAsync($"{Form} >> edit:right-of(text[name=\"IBAN:\"])"));
    }

    [Fact]
    public async Task Ambiguous_anchor_uses_the_nearest_qualifying_label()
    {
        FormWindow.Add(new FakeNode("text", ("name", "Vorname:")).At(600, 20, 80, 20));
        var result = await MatchAsync($"{Form} >> edit:right-of(text[name=\"Vorname:\"])");
        Assert.Same(EditNextTo("Vorname:"), Assert.Single(result.Matches));
        Assert.Contains("matches 2 elements", Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.AmbiguousAnchor).Message);
    }

    [Fact]
    public async Task Selectors_without_anchors_report_no_anchor_counts_and_keep_document_order()
    {
        var result = await MatchAsync($"{Form} >> edit");
        Assert.Equal(5, result.Matches.Count);
        Assert.All(result.AnchorCounts!, c => Assert.Empty(c));
    }

    [Fact]
    public async Task Nested_anchored_matches_are_not_searched_twice_by_the_next_segment()
    {
        // Regression (review S12a): an anchored '>>' segment reported its (nested) matches as disjoint, so the next '>>'
        // searched below both the outer and the inner pane.
        var outer = new FakeNode("pane", ("aid", "Outer")).At(0, 400, 400, 180);
        var inner = new FakeNode("pane", ("aid", "Inner")).At(10, 420, 300, 100);
        inner.Add(new FakeNode("edit", ("aid", "Deep")).At(20, 430, 100, 20));
        outer.Add(inner, new FakeNode("edit", ("aid", "Shallow")).At(20, 540, 100, 20));
        FormWindow.Add(new FakeNode("text", ("name", "Panes:")).At(0, 370, 100, 20), outer);

        var driver = (FakeDriver)_drivers.Default;
        var before = driver.FindCalls.Count;
        var result = await MatchAsync($"{Form} >> pane:below(text[name=\"Panes:\"]) >> edit");
        Assert.Equal(["Deep", "Shallow"], result.Matches.Select(m => m.GetAttribute("aid"))); // document order
        Assert.Equal(1, driver.FindCalls.Skip(before).Count(c => c.Segment.Role == "edit"));
    }

    [Fact]
    public async Task Missing_bounds_counts_each_element_once()
    {
        var hidden = new FakeNode("edit", ("class", "TextBox"));
        FormWindow.ByAid("PersonGroup").Add(hidden);
        var result = await MatchAsync($"{Form} >> group > edit:right-of(> text):below(> text)");
        Assert.StartsWith("1 element(s)", Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCodes.MissingBounds).Message);
    }

    [Fact]
    public async Task Stop_after_works_with_anchored_segments()
    {
        var analysis = SelectorEngine.Analyze($"{Form} >> *:right-of(text[name=\"IBAN:\"])", _drivers);
        var result = await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, MatchOptions.Default with { StopAfter = 1 }, Ct);
        Assert.Same(EditNextTo("IBAN:"), Assert.Single(result.Matches));
    }

    // ----- geometry ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(SpatialRelation.RightOf, 110, 20, 10.0)]
    [InlineData(SpatialRelation.RightOf, 99, 20, 0.0)] // 1 px overlap is within the tolerance
    [InlineData(SpatialRelation.RightOf, 97, 20, null)]
    [InlineData(SpatialRelation.RightOf, 110, 40, null)] // no vertical overlap (half-open: bottom 40 is outside)
    [InlineData(SpatialRelation.LeftOf, -40, 20, 30.0)]
    [InlineData(SpatialRelation.Below, 20, 45, 5.0)]
    [InlineData(SpatialRelation.Above, 20, 0, 10.0)]
    [InlineData(SpatialRelation.Near, 130, 80, 50.0)] // dx 30, dy 40
    [InlineData(SpatialRelation.Near, 90, 25, 0.0)] // overlap without containment
    public void Relations_and_distances(SpatialRelation relation, int x, int y, double? expected)
    {
        var anchor = new NodeBounds(20, 20, 80, 20); // [20, 100) × [20, 40)
        var candidate = new NodeBounds(x, y, 30, 10);
        Assert.Equal(expected, SpatialGeometry.Distance(relation, candidate, anchor));
    }

    [Fact]
    public void Containment_never_relates()
    {
        var group = new NodeBounds(0, 0, 500, 200);
        var label = new NodeBounds(20, 20, 80, 20);
        foreach (var relation in Enum.GetValues<SpatialRelation>())
        {
            Assert.Null(SpatialGeometry.Distance(relation, group, label));
            Assert.Null(SpatialGeometry.Distance(relation, label, group));
        }
    }
}

internal static class FakeNodeExtensions
{
    public static FakeNode Also(this FakeNode node, Action<FakeNode> change)
    {
        change(node);
        return node;
    }
}
