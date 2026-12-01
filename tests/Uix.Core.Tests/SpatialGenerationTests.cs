using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Core.Selectors.Model;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>S12a: generator step 4b, <c>labeledby</c> priority, anchors in the model and <c>selector.anchor</c> (SPEC-PHASE2 §5).</summary>
public class SpatialGenerationTests
{
    private const string Form = "window[aid=\"FormWindow\", process=\"form.exe\"]";

    private readonly FakeNode _desktop = FakeTree.WithForm();
    private readonly FakeDriver _driver;
    private readonly DriverRegistry _drivers;

    public SpatialGenerationTests()
    {
        _driver = new FakeDriver(_desktop);
        _drivers = new DriverRegistry([_driver], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeNode FormWindow => _desktop.ByAid("FormWindow");

    private FakeNode EditNextTo(string label)
    {
        var text = FormWindow.ByName(label);
        var siblings = text.Parent!.Children.ToList();
        return siblings[siblings.IndexOf(text) + 1];
    }

    private async Task<IReadOnlyList<INode>> MatchAsync(string text)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return (await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, cancellationToken: Ct)).Matches;
    }

    // ----- generator --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Vorname:", "edit:right-of(text[name=\"Vorname:\"])")]
    [InlineData("Nachname:", "edit:right-of(text[name=\"Nachname:\"])")]
    [InlineData("IBAN:", "edit:right-of(text[name=\"IBAN:\"])")]
    public async Task Unnamed_fields_get_a_spatial_anchor_instead_of_nth(string label, string expected)
    {
        var target = EditNextTo(label);
        var result = await SelectorGenerator.GenerateAsync(target, _drivers, Ct);
        Assert.Equal($"{Form} >> {expected}", result.Text);
        Assert.True(result.Unique);
        Assert.Equal(GenerationStrategy.SpatialAnchor, result.Strategy);
        Assert.Same(target, Assert.Single(await MatchAsync(result.Text)));

        var anchor = Assert.Single(result.Model.Segments[^1].Anchors!);
        Assert.True(anchor.Included);
        Assert.Same(FormWindow.ByName(label), anchor.Element);
    }

    [Fact]
    public async Task An_intermediate_anchor_comes_before_spatial_anchors()
    {
        // Step 4 (unique below its group) wins over step 4b.
        var result = await SelectorGenerator.GenerateAsync(EditNextTo("Kommentar:"), _drivers, Ct);
        Assert.Equal($"{Form} > group[aid=\"CommentGroup\"] > edit[class=\"TextBox\"]", result.Text);
        Assert.Equal(GenerationStrategy.IntermediateAnchor, result.Strategy);
    }

    [Fact]
    public async Task Labeledby_wins_over_spatial_anchors()
    {
        var target = EditNextTo("Benutzername:");
        var result = await SelectorGenerator.GenerateAsync(target, _drivers, Ct);
        Assert.Equal($"{Form} >> edit[labeledby=\"Benutzername:\"]", result.Text);
        Assert.Equal(GenerationStrategy.Attributes, result.Strategy);
        Assert.Null(result.Model.Segments[^1].Anchors);
    }

    [Fact]
    public async Task The_nearest_match_gets_nth_1_when_no_pair_is_unique()
    {
        // Two edits in the Vorname row: right-of the label both qualify, the nearer one is the target.
        var person = FormWindow.ByAid("PersonGroup");
        var second = new FakeNode("edit", ("class", "TextBox")).At(320, 20, 100, 20);
        person.Add(second);
        var result = await SelectorGenerator.GenerateAsync(EditNextTo("Vorname:"), _drivers, Ct);
        Assert.Equal($"{Form} >> edit:right-of(text[name=\"Vorname:\"]):nth(1)", result.Text);
        Assert.True(result.Unique);
        Assert.Equal(GenerationStrategy.SpatialAnchor, result.Strategy);
    }

    [Fact]
    public async Task Without_label_roles_or_bounds_the_generator_falls_back_to_nth()
    {
        var plainProfile = FakeDriver.UiaLikeGeneration with { LabelRoles = [] };
        var drivers = new DriverRegistry([new FakeDriver(_desktop, generation: plainProfile)], "uia");
        var result = await SelectorGenerator.GenerateAsync(EditNextTo("Vorname:"), drivers, Ct);
        Assert.Equal(GenerationStrategy.Nth, result.Strategy);
        Assert.Contains(":nth(", result.Text);

        EditNextTo("Nachname:").Bounds = null;
        Assert.Equal(GenerationStrategy.Nth, (await SelectorGenerator.GenerateAsync(EditNextTo("Nachname:"), _drivers, Ct)).Strategy);
    }

    [Fact]
    public async Task Step_4b_costs_one_search_per_label_role()
    {
        var before = _driver.FindCount;
        await SelectorGenerator.GenerateAsync(EditNextTo("IBAN:"), _drivers, Ct);
        var labelSearches = _driver.FindCalls.Skip(before).Count(c => c.Segment.Role == "text" && c.Segment.Filters.Count == 0);
        Assert.Equal(1, labelSearches);
    }

    // ----- model ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Relink_takes_anchors_over_structurally_and_builds_them_back()
    {
        var target = EditNextTo("IBAN:");
        var chain = (await _driver.GetPathAsync(target, Ct)).Skip(1).ToArray();
        var model = SelectorModelMapper.Create(chain, _driver);
        Assert.All(model.Segments, s => Assert.Null(s.Anchors));

        const string text = "window >> edit:right-of(TEXT[name=\"IBAN:\"]):left-of(> button, 30):nth(1)";
        var (mapped, diagnostics) = SelectorModelMapper.Map(SelectorParser.Parse(text).Ast!, chain, model, _driver);
        Assert.Empty(diagnostics);
        var anchors = mapped.Segments[^1].Anchors!;
        Assert.Equal([(SpatialRelation.RightOf, "text[name=\"IBAN:\"]", (int?)null), (SpatialRelation.LeftOf, "> button", 30)],
            anchors.Select(a => (a.Relation, a.Selector, a.MaxDistance)));
        Assert.All(anchors, a => Assert.True(a.Included));
        Assert.All(anchors, a => Assert.Null(a.Element));
        Assert.Equal("window >> edit:right-of(text[name=\"IBAN:\"]):left-of(> button, 30):nth(1)", SelectorModelBuilder.Build(mapped, _drivers).Text);

        // Excluded anchors are left out; Cleared() drops them.
        var without = mapped.With(chain.Length - 1, s => s with { Anchors = [s.Anchors![0], s.Anchors[1] with { Included = false }] });
        Assert.Equal("window >> edit:right-of(text[name=\"IBAN:\"]):nth(1)", SelectorModelBuilder.Build(without, _drivers).Text);
        Assert.All(mapped.Cleared().Segments, s => Assert.Null(s.Anchors));
    }

    [Fact]
    public void Builder_reports_a_broken_anchor_text_at_its_position_in_the_whole_selector()
    {
        var model = new SelectorModel(
        [
            new ModelSegment(true, "uia", "edit", null, [], [new ModelAnchor(SpatialRelation.Below, "text[name=", null, true)]),
        ]);
        var result = SelectorModelBuilder.Build(model, _drivers);
        Assert.Equal("edit:below(text[name=)", result.Text);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.SyntaxError, error.Code);
        Assert.Equal(21, error.Span.Start); // the missing string after "="

        var unknownKey = SelectorModelBuilder.Build(new SelectorModel(
            [new ModelSegment(true, "uia", "edit", null, [], [new ModelAnchor(SpatialRelation.Near, "text[label=\"x\"]", 40, true)])]), _drivers);
        Assert.Equal("edit:near(text[label=\"x\"], 40)", unknownKey.Text);
        var diagnostic = Assert.Single(unknownKey.Diagnostics);
        Assert.Equal("label", unknownKey.Text[diagnostic.Span.Start..diagnostic.Span.End]);
    }

    [Theory]
    [InlineData("text, 5", 18)] // would smuggle in a maxDistance
    [InlineData("text) >> button:near(text", 18)] // would add a segment
    [InlineData("text:below(pane)", 18)] // nested pseudo-class
    public void Builder_rejects_anchor_texts_that_only_parse_as_part_of_the_whole_selector(string anchor, int start)
    {
        // Regression (review S12a): the whole built text parsed, so these anchors were accepted without an error.
        var model = new SelectorModel([new ModelSegment(true, "uia", "edit", null, [], [new ModelAnchor(SpatialRelation.RightOf, anchor, null, true)])]);
        var result = SelectorModelBuilder.Build(model, _drivers);
        Assert.Null(result.Ast);
        Assert.Equal($"edit:right-of({anchor})", result.Text);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticCodes.SyntaxError, start), (error.Code, error.Span.Start));
        Assert.StartsWith("Anchor of ':right-of'", error.Message);
    }

    [Fact]
    public void Standalone_anchor_parsing()
    {
        Assert.Equal(Combinator.Child, SelectorParser.ParseAnchor(" > text ").Ast!.Steps[0].Combinator);
        Assert.Equal(Combinator.Descendant, SelectorParser.ParseAnchor(">> group > text").Ast!.Steps[0].Combinator);
        Assert.False(SelectorParser.ParseAnchor("text:below(x)").Success);
        Assert.False(SelectorParser.ParseAnchor("text)").Success);
    }

    // ----- selector.anchor --------------------------------------------------------------------------------------

    [Fact]
    public async Task Anchor_generation_finds_the_relation_and_a_unique_selector()
    {
        var result = await SpatialAnchorGenerator.GenerateAsync(EditNextTo("Vorname:"), FormWindow.ByName("Vorname:"), null, _drivers, Ct);
        Assert.Equal((SpatialRelation.RightOf, "text[name=\"Vorname:\"]", (int?)null, true), (result.Anchor.Relation, result.Anchor.Selector, result.Anchor.MaxDistance, result.Unique));
        Assert.Empty(result.Diagnostics);

        var leftOf = await SpatialAnchorGenerator.GenerateAsync(EditNextTo("IBAN:"), FormWindow.ByName("Prüfen"), null, _drivers, Ct);
        Assert.Equal((SpatialRelation.LeftOf, "button[name=\"Prüfen\"]"), (leftOf.Anchor.Relation, leftOf.Anchor.Selector));

        var below = await SpatialAnchorGenerator.GenerateAsync(EditNextTo("Kommentar:"), FormWindow.ByName("Kommentar:"), FormWindow.ByAid("CommentGroup"), _drivers, Ct);
        Assert.Equal((SpatialRelation.Below, "text[name=\"Kommentar:\"]"), (below.Anchor.Relation, below.Anchor.Selector));
    }

    [Fact]
    public async Task A_far_anchor_becomes_near_with_the_rounded_up_distance()
    {
        var checkbox = FormWindow.Descendants().Single(n => n.Role == "checkbox");
        var result = await SpatialAnchorGenerator.GenerateAsync(checkbox, FormWindow.ByName("Vorname:"), null, _drivers, Ct);
        Assert.Equal((SpatialRelation.Near, (int?)427), (result.Anchor.Relation, result.Anchor.MaxDistance)); // √(330² + 270²) ≈ 426.4
        Assert.Single(await MatchAsync($"{Form} >> checkbox:near({result.Anchor.Selector}, {result.Anchor.MaxDistance})"));
    }

    [Fact]
    public async Task An_anchor_without_stable_attributes_gets_its_position()
    {
        var result = await SpatialAnchorGenerator.GenerateAsync(FormWindow.ByName("Prüfen"), EditNextTo("IBAN:"), null, _drivers, Ct);
        Assert.Equal((SpatialRelation.RightOf, "edit[class=\"TextBox\"]:nth(3)", false), (result.Anchor.Relation, result.Anchor.Selector, result.Unique));
        Assert.Equal(DiagnosticCodes.AmbiguousAnchor, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public async Task Invalid_anchor_requests_are_rejected()
    {
        var edit = EditNextTo("Vorname:");
        await Assert.ThrowsAsync<SpatialAnchorException>(() => SpatialAnchorGenerator.GenerateAsync(edit, edit, null, _drivers, Ct));
        await Assert.ThrowsAsync<SpatialAnchorException>(() =>
            SpatialAnchorGenerator.GenerateAsync(edit, FormWindow.ByName("Vorname:"), FormWindow.ByAid("CommentGroup"), _drivers, Ct));
        await Assert.ThrowsAsync<SpatialAnchorException>(() =>
            SpatialAnchorGenerator.GenerateAsync(edit, FormWindow.ByAid("PersonGroup"), null, _drivers, Ct)); // container
        edit.IsOffscreen = true;
        await Assert.ThrowsAsync<SpatialAnchorException>(() => SpatialAnchorGenerator.GenerateAsync(edit, FormWindow.ByName("Vorname:"), null, _drivers, Ct));
    }
}
