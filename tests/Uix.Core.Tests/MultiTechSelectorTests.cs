using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;
using Uix.Core.Selectors.Model;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>
/// S14 (SPEC-PHASE3 §4, §5): technology switches, namespaces, presence filters, anchors and the generator across a host driver
/// (<c>uia</c>) and a deterministic foreign driver (<see cref="FakeForeignDriver"/>, tech <c>fake</c>).
/// </summary>
public class MultiTechSelectorTests
{
    private const string Anchor = "window[aid=\"ForeignWindow\", process=\"foreign.exe\"]";

    private readonly FakeNode _desktop;
    private readonly FakeNode _foreignRoot;
    private readonly FakeDriver _host;
    private readonly FakeForeignDriver _foreign;
    private readonly DriverRegistry _drivers;

    public MultiTechSelectorTests()
    {
        (_desktop, _foreignRoot) = FakeTree.WithForeign();
        _host = new FakeDriver(_desktop);
        _foreign = new FakeForeignDriver(_foreignRoot);
        _drivers = new DriverRegistry([_host, _foreign], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeNode Foreign(Func<FakeNode, bool> predicate) => _foreignRoot.Descendants().Single(predicate);

    /// <summary>Name of the page (entry root) a foreign match belongs to.</summary>
    private static string? PageOf(INode node)
    {
        var current = (FakeNode?)node;
        while (current is not null && current.Role != "document")
        {
            current = current.Parent;
        }

        return current?.GetAttribute("name");
    }

    private FakeNode ForeignByName(string name) => Foreign(n => n.GetAttribute("name") == name);

    private FakeNode ForeignById(string id) => Foreign(n => n.GetAttribute("attr.id") == id);

    private async Task<MatchResult> MatchAsync(string text, DriverRegistry? drivers = null)
    {
        drivers ??= _drivers;
        var analysis = SelectorEngine.Analyze(text, drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
        return await SelectorMatcher.MatchAsync(analysis.Ast!, drivers, MatchOptions.Default, Ct);
    }

    private IReadOnlyList<SelectorDiagnostic> Check(string text, DriverRegistry? drivers = null)
    {
        var parsed = SelectorParser.Parse(text);
        Assert.True(parsed.Success, parsed.Error?.Message);
        return SelectorChecker.Check(parsed.Ast!, drivers ?? _drivers);
    }

    // ---- presence filter [key] -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("input[attr.disabled]", "input[attr.disabled]")]
    [InlineData("input[ attr.disabled , attr.id=\"agree\" ]", "input[attr.disabled, attr.id=\"agree\"]")]
    [InlineData("button[aid]", "button[aid]")]
    public void Presence_filter_parses_and_formats_without_operator(string text, string canonical)
    {
        var parsed = SelectorParser.Parse(text);
        Assert.True(parsed.Success, parsed.Error?.Message);
        Assert.Contains(parsed.Ast!.Steps[0].Segment.Filters, f => f.Op == FilterOp.Exists && f.Value == "");
        Assert.Equal(canonical, SelectorFormatter.Format(parsed.Ast));
    }

    [Fact]
    public void Presence_filter_span_is_the_key()
    {
        const string text = "input[attr.disabled]";
        var filter = SelectorParser.Parse(text).Ast!.Steps[0].Segment.Filters[0];
        Assert.Equal("attr.disabled", text[filter.Span.Start..filter.Span.End]);
        Assert.Equal(filter.Span, filter.KeySpan);
    }

    [Theory]
    [InlineData("input[attr.disabled i]")]
    [InlineData("input[attr.disabled 0.5]")]
    public void Presence_filter_takes_no_flags(string text) => Assert.False(SelectorParser.Parse(text).Success);

    [Fact]
    public async Task Presence_filter_matches_present_even_empty_attributes_only()
    {
        var present = await MatchAsync(Anchor + " >> fake::input[attr.type=\"checkbox\", attr.disabled]");
        Assert.Same(ForeignById("agree"), Assert.Single(present.Matches));

        // [key=""] keeps its v1 meaning: absent and empty alike.
        var emptyOrAbsent = await MatchAsync(Anchor + " >> fake::input[attr.type=\"checkbox\", attr.disabled=\"\"]");
        Assert.Equal([ForeignById("agree"), ForeignById("news")], emptyOrAbsent.Matches);
    }

    [Fact]
    public async Task Presence_filter_on_uia_means_not_empty()
    {
        var result = await MatchAsync("window[aid=\"ForeignWindow\"] >> button[aid]");
        Assert.Equal("UiaSave", Assert.Single(result.Matches).GetAttribute("aid"));
    }

    // ---- namespaces ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Declared_namespaces_make_any_key_known()
    {
        Assert.Empty(Check(Anchor + " >> fake::div[attr.data-whatever=\"x\", attr.id=\"main\"]"));
        var unknown = Assert.Single(Check(Anchor + " >> fake::div[data.id=\"x\"]"));
        Assert.Equal(DiagnosticCodes.UnknownKey, unknown.Code);
        Assert.Contains("attr.*", unknown.Message);
    }

    [Fact]
    public void Uia_has_no_attr_namespace()
    {
        var diagnostic = Assert.Single(Check("window >> button[attr.id=\"x\"]"));
        Assert.Equal(DiagnosticCodes.UnknownKey, diagnostic.Code);
    }

    [Fact]
    public void Namespaced_keys_sort_after_fixed_keys_alphabetically_and_lower_case()
    {
        var analysis = SelectorEngine.Analyze(Anchor + " >> fake::button[attr.ID=\"b\", Text=\"t\", attr.class=\"c\", name=\"n\"]", _drivers);
        Assert.True(analysis.Ok);
        Assert.EndsWith("fake::button[name=\"n\", text=\"t\", attr.class=\"c\", attr.id=\"b\"]", analysis.Canonical);
    }

    // ---- checker ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("window >> fake::button")]
    [InlineData("window > fake::html")]
    [InlineData("fake::document >> button")]
    [InlineData(">> fake::button[attr.data-testid=\"save\"]")]
    [InlineData("window >> fake::input:right-of(label[text=\"E-Mail:\"])")]
    [InlineData("window >> fake::input:right-of(fake::label[text=\"E-Mail:\"])")]
    public void Valid_switches_have_no_diagnostics(string text) => Assert.Empty(Check(text));

    [Fact]
    public void Switching_back_to_the_host_is_unsupported()
    {
        const string text = "window >> fake::div >> uia::button";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal(DiagnosticCodes.UnsupportedTech, diagnostic.Code);
        Assert.Equal("uia", text[diagnostic.Span.Start..diagnostic.Span.End]);
    }

    [Fact]
    public void An_anchor_stays_in_the_tech_of_its_segment()
    {
        const string text = "window >> fake::input:right-of(uia::text[name=\"E-Mail:\"])";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal(DiagnosticCodes.UnsupportedTech, diagnostic.Code);
        Assert.Equal("uia", text[diagnostic.Span.Start..diagnostic.Span.End]);
        Assert.Contains("anchor", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_driver_that_is_not_ready_gives_TechUnavailable()
    {
        _foreign.Availability = DriverAvailability.Unavailable("no endpoint; start the browser with --remote-debugging-port=0");
        const string text = "window >> fake::button";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal((DiagnosticSeverity.Error, DiagnosticCodes.TechUnavailable), (diagnostic.Severity, diagnostic.Code));
        Assert.Equal("fake", text[diagnostic.Span.Start..diagnostic.Span.End]);
        Assert.Contains("remote-debugging-port", diagnostic.Message);
    }

    [Fact]
    public void Formatter_writes_a_prefix_only_where_the_tech_changes()
    {
        var analysis = SelectorEngine.Analyze("uia::window >> fake::div >> fake::button:right-of(fake::label)", _drivers);
        Assert.True(analysis.Ok);
        Assert.Equal("window >> fake::div >> button:right-of(label)", analysis.Canonical);
    }

    // ---- matcher across the switch ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Descendant_switch_searches_all_entry_roots_in_the_hosts_window_subtree()
    {
        var result = await MatchAsync(Anchor + " >> fake::button[attr.data-testid=\"save\"]");
        Assert.Equal(2, result.Matches.Count); // form page (ForeignHost) and second page (window itself); not the page elsewhere
        Assert.All(result.Matches, m => Assert.Equal("fake", m.Tech));
        Assert.Equal([1, 2], result.SegmentCandidates);
        var attach = Assert.Single(_foreign.AttachCalls);
        Assert.Equal(((INode)_desktop.ByAid("ForeignWindow"), Combinator.Descendant), attach);
    }

    [Fact]
    public async Task Child_switch_only_uses_entry_roots_attached_to_the_host_itself()
    {
        var atWindow = await MatchAsync("window[aid=\"ForeignWindow\"] > fake::html >> button[attr.data-testid=\"save\"]");
        Assert.Equal("Zweite Seite", PageOf(Assert.Single(atWindow.Matches)));

        var atPane = await MatchAsync("window[aid=\"ForeignWindow\"] >> pane[aid=\"ForeignHost\"] > fake::html >> button[name=\"Speichern\"]");
        Assert.Equal("Formular", PageOf(Assert.Single(atPane.Matches)));
    }

    [Fact]
    public async Task Entry_roots_are_transparent_in_selectors()
    {
        var result = await MatchAsync("window[aid=\"ForeignWindow\"] >> fake::document");
        Assert.Empty(result.Matches);
    }

    [Fact]
    public async Task Nth_counts_per_host_across_its_entry_roots()
    {
        var second = await MatchAsync(Anchor + " >> fake::button[attr.data-testid=\"save\"]:nth(2)");
        Assert.Equal("Zweite Seite", PageOf(Assert.Single(second.Matches)));
    }

    [Fact]
    public async Task Shadow_roots_are_ordinary_nodes_and_descendant_searches_reach_them()
    {
        var result = await MatchAsync(Anchor + " >> fake::div[attr.id=\"host\"] > shadow-root > button");
        Assert.Same(ForeignById("shadowbtn"), Assert.Single(result.Matches));
    }

    [Fact]
    public async Task A_host_without_foreign_content_gives_NoForeignContent()
    {
        var result = await MatchAsync("window[aid=\"MainWindow\"] >> fake::button");
        Assert.Empty(result.Matches);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.NoForeignContent), (warning.Severity, warning.Code));
    }

    [Fact]
    public async Task Unreachable_entry_roots_give_PartialResult()
    {
        _foreign.UnreachableRoot = r => r.GetAttribute("name") == "Zweite Seite";
        var result = await MatchAsync(Anchor + " >> fake::button[attr.data-testid=\"save\"]");
        Assert.Single(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("Zweite Seite", StringComparison.Ordinal));
    }

    /// <summary>Review S14 (3): content that exists but does not respond is a partial result, not "no content".</summary>
    [Fact]
    public async Task Only_unreachable_entry_roots_give_PartialResult_without_NoForeignContent()
    {
        _foreign.UnreachableRoot = _ => true;
        var result = await MatchAsync(Anchor + " >> fake::button");
        Assert.Empty(result.Matches);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.NoForeignContent);
    }

    /// <summary>
    /// Review S14 (4): with real window semantics a host without its own window has no entry roots; a nested host with a window
    /// (e.g. a WebView2 pane inside a windowless WPF pane) must still be searched instead of being skipped as "covered".
    /// </summary>
    [Fact]
    public async Task Nested_hosts_with_a_window_are_searched_when_the_outer_host_has_none()
    {
        var window = _desktop.ByAid("ForeignWindow");
        window.Add(new FakeNode("pane", ("aid", "Wrapper")).At(0, 0, 10, 10).Add(new FakeNode("pane", ("aid", "Inner")).Hwnd(0x103).At(0, 0, 10, 10)));
        _foreignRoot.Add(new FakeNode("document", ("name", "Eingebettet")).Hwnd(0x103).Add(
            new FakeNode("html").Add(new FakeNode("body").Add(new FakeNode("button", ("name", "Innen"))))).AsTech("fake"));
        var windows = new[] { _desktop }.Concat(_desktop.Descendants()).Where(n => n.NativeWindow != 0).ToDictionary(n => n.NativeWindow);
        _foreign.AttachedBelow = (host, attached, combinator) =>
        {
            if (host.NativeWindow == 0)
            {
                return false; // like real windows: a windowless host owns no window subtree
            }

            if (combinator == Combinator.Child)
            {
                return host.NativeWindow == attached;
            }

            for (var node = windows.GetValueOrDefault(attached); node is not null; node = node.Parent)
            {
                if (node.NativeWindow == host.NativeWindow)
                {
                    return true;
                }
            }

            return false;
        };

        var result = await MatchAsync("window[aid=\"ForeignWindow\"] >> pane >> fake::button[name=\"Innen\"]");
        Assert.Equal("Innen", Assert.Single(result.Matches).GetAttribute("name"));
    }

    [Fact]
    public async Task First_segment_with_prefix_starts_at_the_foreign_root()
    {
        Assert.Equal(3, (await MatchAsync("fake::document")).Matches.Count);
        Assert.Same(ForeignByName("Fremd"), Assert.Single((await MatchAsync(">> fake::button[name=\"Fremd\"]")).Matches));
        Assert.Same(ForeignByName("Fremd"), Assert.Single((await MatchAsync("fake::document[name=\"Woanders\"] >> button")).Matches));
    }

    [Fact]
    public async Task Spatial_anchor_inherits_the_foreign_tech_and_searches_below_the_host()
    {
        var result = await MatchAsync(Anchor + " >> fake::input:right-of(label[text=\"E-Mail:\"])");
        Assert.Same(ForeignById("email"), result.Matches[0]);
        Assert.Equal(1, Assert.Single(result.AnchorCounts![1]));
    }

    [Fact]
    public async Task Hosts_reached_twice_are_searched_once_per_host_but_matches_count_once()
    {
        var result = await MatchAsync("window[aid=\"ForeignWindow\"] >> pane >> fake::button[attr.data-testid=\"save\"]");
        Assert.Single(result.Matches); // only ForeignHost (0x101) has content; ToolBar and SecondHost have none
    }

    /// <summary>AK-T1 at engine level: a registered foreign driver changes nothing for selectors without a prefix.</summary>
    [Theory]
    [InlineData("window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]")]
    [InlineData(">> button")]
    [InlineData(">> *")]
    [InlineData("window >> pane >> button")]
    [InlineData("window[aid=\"ForeignWindow\"] >> *")]
    [InlineData("window[aid=\"MainWindow\"] > list >> listitem[name=~\"^Rechnung \\d+$\"]:nth(2)")]
    [InlineData("window >> button[aid]")]
    public async Task Selectors_without_prefix_are_unchanged_by_foreign_drivers(string text)
    {
        var hostOnly = new DriverRegistry([new FakeDriver(_desktop)], "uia");
        var plain = await MatchAsync(text, hostOnly);
        var multi = await MatchAsync(text, _drivers);
        Assert.Equal(plain.Matches.Select(m => m.Identity), multi.Matches.Select(m => m.Identity));
        Assert.Equal(plain.SegmentCandidates, multi.SegmentCandidates);
        Assert.Equal(plain.Diagnostics.Select(d => d.Code), multi.Diagnostics.Select(d => d.Code));
        Assert.Empty(_foreign.AttachCalls);
    }

    // ---- chain, generator, model -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Chain_is_the_host_path_to_the_attach_point_then_the_foreign_path_without_entry_root()
    {
        var (root, chain) = await CrossTech.GetChainAsync(ForeignByName("Abbrechen"), _drivers, Ct);
        Assert.Same(_desktop, root);
        Assert.Equal(["window", "pane", "html", "body", "div", "button"], chain.Select(n => n.Role));
        Assert.Equal(["uia", "uia", "fake", "fake", "fake", "fake"], chain.Select(n => n.Tech));
        Assert.Equal("ForeignHost", chain[1].GetAttribute("aid"));
    }

    [Fact]
    public async Task Entry_roots_and_the_foreign_root_are_not_addressable()
    {
        await Assert.ThrowsAsync<UnaddressableElementException>(() => SelectorGenerator.GenerateAsync(_foreignRoot.Children[0], _drivers, Ct));
        await Assert.ThrowsAsync<UnaddressableElementException>(() => SelectorGenerator.GenerateAsync(_foreignRoot, _drivers, Ct));
        var orphan = await Assert.ThrowsAsync<UnaddressableElementException>(() => SelectorGenerator.GenerateAsync(ForeignByName("Fremd"), _drivers, Ct));
        Assert.Contains("hosts", orphan.Message);
    }

    private async Task<GenerationResult> GenerateAsync(FakeNode target)
    {
        var result = await SelectorGenerator.GenerateAsync(target, _drivers, Ct);
        foreach (var text in result.Alternatives.Prepend(result.Text))
        {
            var match = await MatchAsync(text);
            Assert.Same(target, Assert.Single(match.Matches));
        }

        Assert.True(result.Unique, result.Text);
        return result;
    }

    [Fact]
    public async Task Generator_anchors_at_the_host_window_and_switches_for_the_target()
    {
        var result = await GenerateAsync(ForeignByName("Abbrechen"));
        Assert.Equal(Anchor + " >> fake::button[name=\"Abbrechen\"]", result.Text);
        Assert.Equal(GenerationStrategy.Attributes, result.Strategy);
        Assert.Equal(["uia", "uia", "fake", "fake", "fake", "fake"], result.Model.Segments.Select(s => s.Tech));
    }

    [Fact]
    public async Task Generator_prefers_the_test_id()
    {
        var result = await GenerateAsync(ForeignById("shadowbtn"));
        Assert.Equal(Anchor + " >> fake::button[attr.id=\"shadowbtn\"]", result.Text);
    }

    [Fact]
    public async Task Generator_uses_the_attach_point_as_intermediate_anchor()
    {
        var bodies = _foreignRoot.Descendants().Where(n => n.Role == "body").ToArray();
        bodies[0].Add(new FakeNode("button", ("name", "Drucken")).AsTech("fake").At(300, 100, 80, 30));
        bodies[1].Add(new FakeNode("button", ("name", "Drucken")).AsTech("fake").At(300, 610, 80, 30));

        var result = await GenerateAsync(bodies[0].Children[^1]);
        Assert.Equal(Anchor + " > pane[aid=\"ForeignHost\"] >> fake::button[name=\"Drucken\"]", result.Text);
        Assert.Equal(GenerationStrategy.IntermediateAnchor, result.Strategy);
    }

    [Fact]
    public async Task Generator_positions_per_host_across_entry_roots()
    {
        var second = _foreignRoot.Children[1].Descendants().Single(n => n.Role == "button");
        var result = await GenerateAsync(second);
        Assert.Equal(GenerationStrategy.Nth, result.Strategy);
        Assert.EndsWith(":nth(2)", result.Text);
        Assert.Contains(" >> fake::button[", result.Text);
    }

    [Fact]
    public async Task Generator_uses_foreign_labels_as_spatial_anchors()
    {
        var form = _foreignRoot.Children[0].Descendants().Single(n => n.GetAttribute("attr.id") == "main");
        var unnamed = new FakeNode("input", ("attr.type", "text")).AsTech("fake").At(400, 60, 200, 20);
        form.Add(new FakeNode("label", ("text", "PLZ:")).AsTech("fake").At(310, 60, 80, 20), unnamed);
        var result = await GenerateAsync(unnamed);
        Assert.Equal(GenerationStrategy.SpatialAnchor, result.Strategy);
        Assert.Contains("fake::input:right-of(label[text=\"PLZ:\"])", result.Text);
    }

    [Fact]
    public async Task Model_lists_namespaced_attributes_and_offers_empty_ones_as_presence_filter()
    {
        var result = await GenerateAsync(ForeignById("agree"));
        var segment = result.Model.Segments[^1];
        Assert.Equal(["attr.disabled", "attr.id", "attr.type"], segment.Attributes.Select(a => a.Key));
        Assert.Equal(FilterOp.Exists, segment.Attribute("attr.disabled")!.Op);
        Assert.Equal(FilterOp.Equals, segment.Attribute("attr.type")!.Op);
    }

    [Fact]
    public void Built_text_switches_tech_once_and_parses_back()
    {
        var model = new SelectorModel(
        [
            new ModelSegment(true, "uia", "window", null, [new ModelAttribute("aid", FilterOp.Equals, "ForeignWindow", true)]),
            new ModelSegment(true, "uia", "pane", null, [new ModelAttribute("aid", FilterOp.Equals, "ForeignHost", true)]),
            new ModelSegment(true, "fake", "html", null, []),
            new ModelSegment(false, "fake", "body", null, []),
            new ModelSegment(true, "fake", "input", null,
                [new ModelAttribute("attr.disabled", FilterOp.Exists, "ignored", true), new ModelAttribute("attr.id", FilterOp.Equals, "agree", true)]),
        ]);
        var built = SelectorModelBuilder.Build(model, _drivers);
        Assert.Empty(built.Diagnostics);
        Assert.Equal("window[aid=\"ForeignWindow\"] > pane[aid=\"ForeignHost\"] > fake::html >> input[attr.disabled, attr.id=\"agree\"]", built.Text);
    }

    [Fact]
    public async Task Built_cross_tech_child_selector_finds_the_target()
    {
        var match = await MatchAsync("window[aid=\"ForeignWindow\"] > pane[aid=\"ForeignHost\"] > fake::html >> input[attr.disabled, attr.id=\"agree\"]");
        Assert.Same(ForeignById("agree"), Assert.Single(match.Matches));
    }

    [Fact]
    public async Task Text_maps_onto_a_chain_across_technologies()
    {
        var target = ForeignByName("Abbrechen");
        var (_, chain) = await CrossTech.GetChainAsync(target, _drivers, Ct);
        var empty = SelectorModelMapper.Create(chain, _drivers);
        var ast = SelectorParser.Parse("window[aid=\"ForeignWindow\"] >> fake::button[name=\"Abbrechen\"]").Ast!;
        var (model, diagnostics) = SelectorModelMapper.Map(ast, chain, empty, _drivers);
        Assert.Empty(diagnostics);
        Assert.Equal([true, false, false, false, false, true], model.Segments.Select(s => s.Included));

        // A segment of the wrong tech does not map strictly: the panel would describe another element.
        var wrong = SelectorParser.Parse("window[aid=\"ForeignWindow\"] >> button[name=\"Abbrechen\"]").Ast!;
        var (_, findings) = SelectorModelMapper.Map(wrong, chain, empty, _drivers);
        Assert.Contains(findings, d => d.Code == SelectorModelMapper.TargetNotMapped);
    }

    [Fact]
    public async Task Spatial_anchor_generation_requires_the_same_tech()
    {
        var input = ForeignById("email");
        var label = Foreign(n => n.Role == "label" && n.GetAttribute("text") == "E-Mail:");
        var result = await SpatialAnchorGenerator.GenerateAsync(input, label, null, _drivers, Ct);
        Assert.Equal(SpatialRelation.RightOf, result.Anchor.Relation);
        Assert.Equal("label[text=\"E-Mail:\"]", result.Anchor.Selector);
        Assert.True(result.Unique);

        await Assert.ThrowsAsync<SpatialAnchorException>(() => SpatialAnchorGenerator.GenerateAsync(input, _desktop.ByAid("UiaSave"), null, _drivers, Ct));
    }
}
