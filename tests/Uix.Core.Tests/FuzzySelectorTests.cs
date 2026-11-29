using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

/// <summary>The fuzzy operator <c>~=</c> with optional threshold (SPEC-PHASE2 §4.1/§4.2): syntax, canonical form, checks, matching.</summary>
public class FuzzySelectorTests
{
    private readonly FakeNode _desktop = FakeTree.WithGeneratorCases();
    private readonly DriverRegistry _drivers;

    public FuzzySelectorTests()
    {
        _drivers = new DriverRegistry([new FakeDriver(_desktop)], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Filter Parse(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.True(result.Success, $"'{text}': {result.Error?.Message}");
        return Assert.Single(result.Ast!.Steps[0].Segment.Filters);
    }

    private static SelectorDiagnostic Fails(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.False(result.Success, $"'{text}' should not parse");
        Assert.Equal(DiagnosticCodes.SyntaxError, result.Error!.Code);
        Assert.NotEmpty(result.Error.Expected ?? []);
        return result.Error;
    }

    private string Canonical(string text) => SelectorEngine.Analyze(text, _drivers).Canonical!;

    private async Task<string[]> NamesAsync(string text)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        var result = await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, cancellationToken: Ct);
        return result.Matches.Select(n => n.GetAttribute("name") ?? n.GetAttribute("aid") ?? n.Role).ToArray();
    }

    // ----- parser -----------------------------------------------------------------------------------------------

    [Fact]
    public void Fuzzy_operator_without_threshold_uses_the_default()
    {
        const string text = "button[name~=\"Speichern\"]";
        var filter = Parse(text);
        Assert.Equal((FilterOp.Fuzzy, "Speichern", false, (double?)null), (filter.Op, filter.Value, filter.CaseInsensitive, filter.Threshold));
        Assert.Equal(0.8, filter.EffectiveThreshold);
        Assert.Equal("~=", text[filter.OpSpan.Start..filter.OpSpan.End]);
        Assert.Equal("name~=\"Speichern\"", text[filter.Span.Start..filter.Span.End]);
    }

    [Theory]
    [InlineData("button[name~=\"x\" 0.7]", 0.7, false)]
    [InlineData("button[name~=\"x\" 0.7 i]", 0.7, true)]
    [InlineData("button[name~=\"x\"0.7i]", 0.7, true)]
    [InlineData("button[ name ~= \"x\"  0.75  i ]", 0.75, true)]
    [InlineData("button[name~=\"x\" 1]", 1.0, false)]
    [InlineData("button[name~=\"x\" 1.0]", 1.0, false)]
    [InlineData("button[name~=\"x\" 0.001]", 0.001, false)]
    [InlineData("button[name~=\"x\" 0.800]", 0.8, false)]
    public void Threshold_and_case_flag(string text, double threshold, bool caseInsensitive)
    {
        var filter = Parse(text);
        Assert.Equal(FilterOp.Fuzzy, filter.Op);
        Assert.Equal(threshold, filter.Threshold);
        Assert.Equal(caseInsensitive, filter.CaseInsensitive);
        Assert.Equal("]", text[filter.Span.End..].Trim()); // the span covers threshold and flag
    }

    [Fact]
    public void Threshold_parsing_ignores_the_current_culture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(0.75, Parse("button[name~=\"x\" 0.75]").Threshold);
            Assert.Equal("button[name~=\"x\" 0.75]", Canonical("button[name~=\"x\" 0.75]"));
            Fails("button[name~=\"x\" 0,75]");
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [InlineData("button[name=\"x\" 0.7]", 16)]
    [InlineData("button[name*=\"x\" 0.7 i]", 17)]
    [InlineData("button[name=~\"x\" 1]", 17)]
    public void Threshold_is_only_allowed_after_the_fuzzy_operator(string text, int start)
    {
        var error = Fails(text);
        Assert.Equal(start, error.Span.Start);
        Assert.Contains("only allowed after '~='", error.Message);
    }

    [Theory]
    [InlineData("button[name~=\"x\" 0]")]
    [InlineData("button[name~=\"x\" 0.0]")]
    [InlineData("button[name~=\"x\" 1.5]")]
    [InlineData("button[name~=\"x\" 2]")]
    [InlineData("button[name~=\"x\" 10]")]
    public void Threshold_must_be_in_the_half_open_unit_interval(string text)
    {
        var error = Fails(text);
        Assert.Equal(17, error.Span.Start);
        Assert.Contains("greater than 0 and at most 1", error.Message);
    }

    [Theory]
    [InlineData("button[name~=\"x\" 00.5]")]
    [InlineData("button[name~=\"x\" 01]")]
    [InlineData("button[name~=\"x\" 00.500]")]
    public void Threshold_has_exactly_one_digit_before_the_point(string text)
    {
        // Review S11: the grammar is digit ['.' digit{1,3}]; "00.5" was silently rewritten to 0.5.
        var error = Fails(text);
        Assert.Equal(17, error.Span.Start);
        Assert.Contains("one digit before the point", error.Message);
    }

    [Fact]
    public void Threshold_has_at_most_three_decimals()
    {
        var error = Fails("button[name~=\"x\" 0.8001]");
        Assert.Equal(new TextSpan(17, 23), error.Span);
        Assert.Contains("3 decimal places", error.Message);
    }

    [Theory]
    [InlineData("button[name~=\"x\" 0.]", 19)]
    [InlineData("button[name~=\"x\" i 0.7]", 19)]
    [InlineData("button[name~=\"x\" 0.7 0.8]", 21)]
    [InlineData("button[name~ \"x\"]", 11)]
    [InlineData("button[name~\"x\"]", 11)]
    public void Malformed_fuzzy_filters_report_their_position(string text, int start) => Assert.Equal(start, Fails(text).Span.Start);

    [Fact]
    public void Expected_operators_include_the_fuzzy_operator() =>
        Assert.Contains("'~='", Fails("button[name \"x\"]").Expected!);

    // ----- canonical form ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("button[name~=\"x\"]", "button[name~=\"x\"]")]
    [InlineData("button[name~=\"x\" 0.8]", "button[name~=\"x\"]")]
    [InlineData("button[name~=\"x\" 0.80 i]", "button[name~=\"x\" i]")]
    [InlineData("button[name~=\"x\"0.750i]", "button[name~=\"x\" 0.75 i]")]
    [InlineData("button[name ~= \"x\" 1.0]", "button[name~=\"x\" 1]")]
    [InlineData("button[name~=\"x\" 0.001]", "button[name~=\"x\" 0.001]")]
    [InlineData("button[process=\"a.exe\", name~=\"x\" 0.7, aid~=\"y\"]", "button[aid~=\"y\", name~=\"x\" 0.7, process=\"a.exe\"]")]
    public void Canonical_form_omits_the_default_and_uses_the_shortest_invariant_number(string input, string expected) =>
        Assert.Equal(expected, Canonical(input));

    [Fact]
    public void Formatter_never_writes_a_threshold_for_other_operators()
    {
        var ast = new SelectorAst([new Step(Combinator.Child, new Segment(null, "button",
            [new Filter("name", FilterOp.Equals, "x", false, default, default, default, Threshold: 0.5)], null, default, default))]);
        Assert.Equal("button[name=\"x\"]", SelectorFormatter.Format(ast, _drivers));
    }

    // ----- checker ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("^Rechnung")]
    [InlineData("1001$")]
    [InlineData("Rechnung \\d+")]
    [InlineData("\\w+")]
    [InlineData("a\\sb")]
    [InlineData("Rechnung.*")]
    [InlineData("Rechnung.+")]
    [InlineData("(?i)rechnung")]
    public void Values_that_look_like_a_regex_get_a_warning_at_the_operator(string value)
    {
        var text = $"listitem[name~=\"{value}\"]";
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok);
        var warning = Assert.Single(analysis.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.FuzzyLooksLikeRegex), (warning.Severity, warning.Code));
        Assert.Equal("~=", text[warning.Span.Start..warning.Span.End]);
        Assert.Contains("'=~'", warning.Message);
    }

    [Theory]
    [InlineData("listitem[name~=\"Rechnung 1001\"]")]
    [InlineData("listitem[name~=\"a.b (x)\"]")]
    [InlineData("listitem[name~=\"5 $ x\"]")]
    [InlineData("listitem[name=~\"^Rechnung \\d+$\"]")]
    [InlineData("listitem[name=\"^Rechnung.*$\"]")]
    public void Plain_values_and_other_operators_get_no_fuzzy_warning(string text) =>
        Assert.DoesNotContain(SelectorEngine.Analyze(text, _drivers).Diagnostics, d => d.Code == DiagnosticCodes.FuzzyLooksLikeRegex);

    // ----- matcher ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Typos_match_with_the_default_threshold()
    {
        Assert.Equal(["Click me"], await NamesAsync("window[aid=\"MainWindow\"] > button[name~=\"Clik me\"]"));
        Assert.Equal(["UI 10 s einfrieren"], await NamesAsync("window[aid=\"MainWindow\"] >> button[name~=\"UI 10 s einfriren\"]"));
        Assert.Equal(["Speichern"], await NamesAsync(">> button[name~=\"Speicehrn\"]"));
    }

    [Fact]
    public async Task Umlaut_variants_match()
    {
        Assert.Equal(["Übernehmen", "Übernehmen"], await NamesAsync(">> button[name~=\"Ubernehmen\"]"));
        Assert.Equal(["Löschen", "Löschen", "Löschen"], await NamesAsync(">> button[name~=\"Loschen\"]"));
    }

    [Fact]
    public async Task Clearly_different_texts_do_not_match()
    {
        Assert.Empty(await NamesAsync(">> button[name~=\"Abbrechen\"]"));
        Assert.Equal(["OK"], await NamesAsync(">> button[name~=\"OK\"]"));
        Assert.Equal(["Drucken"], await NamesAsync(">> button[name~=\"Drucken\"]"));
    }

    [Fact]
    public async Task Threshold_controls_how_close_a_value_must_be()
    {
        const string list = "window[aid=\"MainWindow\"] > list[aid=\"ItemsList\"] > ";
        Assert.Equal(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003"], await NamesAsync(list + "listitem[name~=\"Rechnung 1001\"]"));
        Assert.Equal(["Rechnung 1001"], await NamesAsync(list + "listitem[name~=\"Rechnung 1001\" 0.95]"));
        Assert.Equal(["Rechnung 1001"], await NamesAsync(list + "listitem[name~=\"Rechnung 1001\" 1]"));
        Assert.Empty(await NamesAsync(list + "listitem[name~=\"Rechnung\"]")); // 1 − 5/13 ≈ 0.62
        Assert.Equal(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003"], await NamesAsync(list + "listitem[name~=\"Rechnung\" 0.6]"));
        Assert.Equal(["Rechnung 1002"], await NamesAsync(list + "listitem[name~=\"Rechnung 1001\"]:nth(2)"));
    }

    [Fact]
    public async Task Case_flag_folds_case()
    {
        Assert.Empty(await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name~=\"RECHNUNGEN\"]"));
        Assert.Equal(["Rechnungen"], await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name~=\"RECHNUNGEN\" i]"));
        Assert.Equal(["Rechnungen"], await NamesAsync("window[aid=\"MainForm\"] >> treeitem[name~=\"RECHNUNEGN\" 0.8 i]"));
    }

    [Fact]
    public async Task Missing_attributes_compare_as_the_empty_string()
    {
        Assert.Empty(await NamesAsync("window[aid=\"MainWindow\"] >> edit[name~=\"x\"]"));
        Assert.Equal(["NameTextBox"], await NamesAsync("window[aid=\"MainWindow\"] >> edit[name~=\"\"]"));
    }

    [Fact]
    public async Task Whitespace_differences_do_not_matter()
    {
        Assert.Equal(["Click me"], await NamesAsync("window[aid=\"MainWindow\"] > button[name~=\"  Click    me \" 1]"));
    }

    [Fact]
    public async Task Fuzzy_filters_combine_with_other_filters()
    {
        Assert.Equal(["Click me"], await NamesAsync(">> button[aid=\"NotepadButton\", name~=\"Clik me\"]"));
        Assert.Equal(["Rechnung 1001", "Rechnung 1002"], await NamesAsync("window[name~=\"Uix TestApp (WinForm)\"] >> listitem[name~=\"Rechnung 100\"]"));
    }
}
