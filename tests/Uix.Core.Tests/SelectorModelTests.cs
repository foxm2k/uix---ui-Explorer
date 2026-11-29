using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Model;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary><c>SelectorModel</c> ↔ text (SPEC §5.6): the basis of the attribute panel (S7).</summary>
public class SelectorModelTests
{
    private readonly FakeNode _desktop = FakeTree.Desktop();
    private readonly FakeDriver _driver;
    private readonly DriverRegistry _drivers;

    public SelectorModelTests()
    {
        _driver = new FakeDriver(_desktop);
        _drivers = new DriverRegistry([_driver], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Chain top-level → node and its empty model.</summary>
    private async Task<(IReadOnlyList<INode> Chain, SelectorModel Model)> ChainAsync(FakeNode node)
    {
        var chain = (await _driver.GetPathAsync(node, Ct)).Skip(1).ToArray();
        return (chain, SelectorModelMapper.Create(chain, _driver));
    }

    private static SelectorModel Select(SelectorModel model, int index, params string[] keys) =>
        model.With(index, s => s.WithAttributes(a => a with { Included = keys.Contains(a.Key) }) with { Included = true });

    private string Build(SelectorModel model) => SelectorModelBuilder.Build(model, _drivers).Text;

    [Fact]
    public async Task Model_lists_every_available_attribute_of_every_ancestor_and_selects_nothing()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002").Children[0]); // the text inside the item
        Assert.Equal(["window", "list", "listitem", "text"], model.Segments.Select(s => s.Role));
        Assert.All(model.Segments, s => Assert.False(s.Included));
        Assert.Equal(["aid", "name", "class", "fw", "process"], model.Segments[0].Attributes.Select(a => a.Key));
        Assert.All(model.Segments.SelectMany(s => s.Attributes), a => Assert.False(a.Included));
        Assert.Equal(["aid", "fw"], model.Segments[1].Attributes.Select(a => a.Key)); // only keys with a value
        Assert.Equal("Rechnung 1002", model.Segments[3].Attribute("name")!.Value);
        Assert.All(model.Segments, s => Assert.Equal("uia", s.Tech));
        Assert.Equal(4, chain.Count);
    }

    [Fact]
    public async Task Volatile_values_are_flagged()
    {
        var desktop = FakeTree.WithGeneratorCases();
        var driver = new FakeDriver(desktop);
        var chain = (await driver.GetPathAsync(desktop.ByName("Speichern"), Ct)).Skip(1).ToArray();
        var model = SelectorModelMapper.Create(chain, driver);
        Assert.True(model.Segments[^1].Attribute("aid")!.Volatile);
        Assert.False(model.Segments[^1].Attribute("name")!.Volatile);
        Assert.False(model.Segments[0].Attribute("aid")!.Volatile);
    }

    [Fact]
    public async Task Neighbours_use_child_combinator_gaps_use_descendant()
    {
        var (_, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        Assert.Equal("window[aid=\"MainWindow\"] > list[aid=\"ItemsList\"] > listitem[name=\"Rechnung 1002\"]",
            Build(Select(Select(Select(model, 0, "aid"), 1, "aid"), 2, "name")));

        // Deselecting the middle segment turns '>' into '>>' (AK7).
        Assert.Equal("window[aid=\"MainWindow\"] >> listitem[name=\"Rechnung 1002\"]", Build(Select(Select(model, 0, "aid"), 2, "name")));
    }

    [Fact]
    public async Task Without_the_top_level_segment_the_selector_starts_with_descendant()
    {
        var (_, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        Assert.Equal(">> list[aid=\"ItemsList\"] > listitem", Build(Select(Select(model, 1, "aid"), 2)));
    }

    [Fact]
    public async Task Operators_case_flag_nth_and_key_order_come_from_the_model()
    {
        var (_, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        model = Select(model, 0, "process", "aid");
        model = model.With(2, s => s with
        {
            Included = true,
            Nth = 2,
            Attributes = s.Attributes.Select(a => a.Key == "name" ? a with { Included = true, Op = FilterOp.Regex, Value = "^Rechnung \\d+$", CaseInsensitive = true } : a).ToArray(),
        });
        Assert.Equal("window[aid=\"MainWindow\", process=\"Uix.TestApp.Wpf.exe\"] >> listitem[name=~\"^Rechnung \\d+$\" i]:nth(2)", Build(model));
    }

    [Fact]
    public void Empty_selection_is_an_EmptyModel_error()
    {
        var result = SelectorModelBuilder.Build(new SelectorModel([new ModelSegment(false, "uia", "window", null, [])]), _drivers);
        Assert.Equal("", result.Text);
        Assert.Null(result.Ast);
        Assert.Equal(SelectorModelBuilder.EmptyModel, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Invalid_parts_are_reported_with_positions_in_the_built_text()
    {
        var model = new SelectorModel(
        [
            new ModelSegment(true, "uia", "window", null, [new ModelAttribute("label", FilterOp.Equals, "x", true), new ModelAttribute("name", FilterOp.Regex, "(", true)]),
        ]);
        var result = SelectorModelBuilder.Build(model, _drivers);
        Assert.Equal("window[name=~\"(\", label=\"x\"]", result.Text);
        var unknownKey = result.Diagnostics.Single(d => d.Code == DiagnosticCodes.UnknownKey);
        Assert.Equal("label", result.Text[unknownKey.Span.Start..unknownKey.Span.End]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.InvalidRegex);

        var badRole = SelectorModelBuilder.Build(new SelectorModel([new ModelSegment(true, "uia", "my role", null, [])]), _drivers);
        Assert.Equal(DiagnosticCodes.SyntaxError, Assert.Single(badRole.Diagnostics).Code);
    }

    [Fact]
    public async Task Text_maps_onto_the_chain_including_operators_and_nth()
    {
        var target = _desktop.ByName("Rechnung 1002");
        var (chain, model) = await ChainAsync(target);
        var ast = SelectorParser.Parse("window[process=\"Uix.TestApp.Wpf.exe\"] >> listitem[name^=\"Rechnung\" i]:nth(2)").Ast!;
        var (mapped, diagnostics) = SelectorModelMapper.Map(ast, chain, model, _driver);

        Assert.Empty(diagnostics);
        Assert.Equal([true, false, true], mapped.Segments.Select(s => s.Included));
        var name = mapped.Segments[2].Attribute("name")!;
        Assert.Equal((FilterOp.StartsWith, "Rechnung", true, true), (name.Op, name.Value, name.CaseInsensitive, name.Included));
        Assert.Equal(2, mapped.Segments[2].Nth);
        Assert.True(mapped.Segments[0].Attribute("process")!.Included);
        Assert.False(mapped.Segments[0].Attribute("aid")!.Included);

        // Round trip: the panel reproduces the (canonical) text.
        Assert.Equal(SelectorFormatter.Format(ast, _drivers), Build(mapped));
    }

    [Fact]
    public async Task Fuzzy_filters_map_with_their_threshold_and_round_trip()
    {
        var target = _desktop.ByName("Rechnung 1002");
        var (chain, model) = await ChainAsync(target);
        var ast = SelectorParser.Parse("window[aid=\"MainWindow\"] >> listitem[name~=\"rechnung 1020\" 0.7 i]").Ast!;
        var (mapped, diagnostics) = SelectorModelMapper.Map(ast, chain, model, _driver);

        Assert.Empty(diagnostics); // strict: the fuzzy filter is checked against the element's value like any other filter
        var name = mapped.Segments[2].Attribute("name")!;
        Assert.Equal((FilterOp.Fuzzy, "rechnung 1020", true, true, (double?)0.7), (name.Op, name.Value, name.CaseInsensitive, name.Included, name.Threshold));
        Assert.Equal("window[aid=\"MainWindow\"] >> listitem[name~=\"rechnung 1020\" 0.7 i]", Build(mapped));
    }

    [Fact]
    public async Task Default_threshold_maps_to_no_threshold()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        var (mapped, _) = SelectorModelMapper.Map(SelectorParser.Parse(">> listitem[name~=\"Rechnung 1002\" 0.800]").Ast!, chain, model, _driver);
        Assert.Null(mapped.Segments[2].Attribute("name")!.Threshold);
        Assert.Equal(">> listitem[name~=\"Rechnung 1002\"]", Build(mapped));
    }

    [Fact]
    public async Task Fuzzy_filter_that_does_not_fit_the_element_falls_back_to_the_loose_mapping()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        var (mapped, diagnostics) = SelectorModelMapper.Map(SelectorParser.Parse(">> listitem[name~=\"Gutschrift\"]").Ast!, chain, model, _driver);
        Assert.Contains(diagnostics, d => d.Code == SelectorModelMapper.LooseMapping);
        Assert.Equal(FilterOp.Fuzzy, mapped.Segments[2].Attribute("name")!.Op);
    }

    [Fact]
    public async Task Builder_writes_thresholds_only_for_the_fuzzy_operator()
    {
        var (_, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        SelectorModel With(FilterOp op, double? threshold) => model.With(2, s => s with
        {
            Included = true,
            Attributes = s.Attributes.Select(a => a.Key == "name" ? a with { Included = true, Op = op, Threshold = threshold } : a).ToArray(),
        });

        Assert.Equal(">> listitem[name~=\"Rechnung 1002\" 0.65]", Build(With(FilterOp.Fuzzy, 0.65)));
        Assert.Equal(">> listitem[name~=\"Rechnung 1002\"]", Build(With(FilterOp.Fuzzy, 0.8)));
        Assert.Equal(">> listitem[name~=\"Rechnung 1002\"]", Build(With(FilterOp.Fuzzy, null)));
        Assert.Equal(">> listitem[name=\"Rechnung 1002\"]", Build(With(FilterOp.Equals, 0.65))); // left over after switching the operator

        var invalid = SelectorModelBuilder.Build(With(FilterOp.Fuzzy, 0.12345), _drivers);
        Assert.Equal(DiagnosticCodes.SyntaxError, Assert.Single(invalid.Diagnostics).Code);
    }

    [Fact]
    public async Task Child_combinator_must_map_to_the_parent_and_descendant_prefers_the_nearest_ancestor()
    {
        var target = _desktop.ByName("Rechnung 1002");
        var (chain, model) = await ChainAsync(target);

        var (child, _) = SelectorModelMapper.Map(SelectorParser.Parse(">> list > listitem").Ast!, chain, model, _driver);
        Assert.Equal([false, true, true], child.Segments.Select(s => s.Included));

        // '*' could be the window or the list: the nearest ancestor (list) wins.
        var (descendant, _) = SelectorModelMapper.Map(SelectorParser.Parse(">> * >> listitem").Ast!, chain, model, _driver);
        Assert.Equal([false, true, true], descendant.Segments.Select(s => s.Included));

        // Backtracking: 'window > *' forces '*' to be the window's child.
        var (forced, _) = SelectorModelMapper.Map(SelectorParser.Parse("window > * >> listitem").Ast!, chain, model, _driver);
        Assert.Equal([true, true, true], forced.Segments.Select(s => s.Included));
    }

    [Fact]
    public async Task Filters_on_missing_attributes_are_kept_and_duplicates_reported()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        var (mapped, diagnostics) = SelectorModelMapper.Map(
            SelectorParser.Parse(">> listitem[aid=\"\", name^=\"R\", name$=\"2\"]").Ast!, chain, model, _driver);
        Assert.Contains(mapped.Segments[2].Attributes, a => a is { Key: "aid", Value: "", Included: true });
        Assert.Equal(SelectorModelMapper.UnmappedFilter, Assert.Single(diagnostics).Code);
    }

    [Fact]
    public async Task Text_that_does_not_fit_maps_by_role_and_reports_the_rest()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002"));
        var (mapped, diagnostics) = SelectorModelMapper.Map(
            SelectorParser.Parse("window[aid=\"Other\"] >> tree >> listitem[name=\"Rechnung 9999\"]").Ast!, chain, model, _driver);

        Assert.Equal([true, false, true], mapped.Segments.Select(s => s.Included)); // window and listitem by role
        Assert.Equal("Rechnung 9999", mapped.Segments[2].Attribute("name")!.Value);  // the text's value is kept
        Assert.Equal([SelectorModelMapper.LooseMapping, SelectorModelMapper.UnmappedSegment], diagnostics.Select(d => d.Code));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains("'tree'", diagnostics[1].Message);
    }

    [Fact]
    public async Task A_last_segment_for_another_element_is_reported()
    {
        var (chain, model) = await ChainAsync(_desktop.ByName("Rechnung 1002").Children[0]); // the text inside the item
        var (mapped, diagnostics) = SelectorModelMapper.Map(SelectorParser.Parse("window >> listitem").Ast!, chain, model, _driver);
        Assert.Contains(diagnostics, d => d.Code == SelectorModelMapper.TargetNotMapped);
        Assert.False(mapped.Segments[^1].Included);
    }

    [Fact]
    public async Task Backtracking_is_polynomial_for_hostile_text()
    {
        // 25 '>> *' steps that match everything, ending in a role that never fits: exponential without memoisation.
        var deep = new FakeNode("window", ("aid", "Deep"));
        var node = deep;
        for (var i = 0; i < 40; i++)
        {
            var child = new FakeNode("pane");
            node.Add(child);
            node = child;
        }

        var target = new FakeNode("text", ("name", "leaf"));
        node.Add(target);
        _desktop.Add(deep);
        var (chain, model) = await ChainAsync(target);
        var text = "window " + string.Concat(Enumerable.Repeat(">> * ", 25)) + ">> text[name=\"other\"]";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SelectorModelMapper.Map(SelectorParser.Parse(text).Ast!, chain, model, _driver);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed.TotalMilliseconds:0} ms");
    }
}
