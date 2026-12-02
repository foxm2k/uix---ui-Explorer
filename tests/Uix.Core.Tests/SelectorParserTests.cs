using Uix.Core.Selectors;

namespace Uix.Core.Tests;

public class SelectorParserTests
{
    private static SelectorAst Ok(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.True(result.Success, $"'{text}': {result.Error?.Message}");
        Assert.Null(result.Error);
        return result.Ast!;
    }

    private static SelectorDiagnostic Fails(string text)
    {
        var result = SelectorParser.Parse(text);
        Assert.False(result.Success, $"'{text}' should not parse");
        Assert.Null(result.Ast);
        var error = result.Error!;
        Assert.Equal(DiagnosticCodes.SyntaxError, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.InRange(error.Span.Start, 0, text.Length);
        Assert.InRange(error.Span.End, error.Span.Start, text.Length);
        Assert.NotEmpty(error.Expected ?? []);
        return error;
    }

    [Fact]
    public void Single_role_matches_top_level_by_default()
    {
        var ast = Ok("window");
        var step = Assert.Single(ast.Steps);
        Assert.Equal(Combinator.Child, step.Combinator);
        Assert.False(ast.LeadingDescendant);
        Assert.Equal("window", step.Segment.Role);
        Assert.Null(step.Segment.Tech);
        Assert.Empty(step.Segment.Filters);
        Assert.Null(step.Segment.Nth);
        Assert.Equal(new TextSpan(0, 6), step.Segment.Span);
        Assert.Equal(new TextSpan(0, 6), step.Segment.RoleSpan);
    }

    [Fact]
    public void Leading_descendant_and_combinators()
    {
        var ast = Ok(">> pane > button >> text");
        Assert.True(ast.LeadingDescendant);
        Assert.Equal([Combinator.Descendant, Combinator.Child, Combinator.Descendant], ast.Steps.Select(s => s.Combinator));
        Assert.Equal(["pane", "button", "text"], ast.Steps.Select(s => s.Segment.Role));
    }

    [Theory]
    [InlineData("window>button")]
    [InlineData("window >button")]
    [InlineData("  window   >   button  ")]
    [InlineData("\twindow\r\n>\nbutton")]
    public void Whitespace_around_combinators_is_insignificant(string text)
    {
        var ast = Ok(text);
        Assert.Equal(["window", "button"], ast.Steps.Select(s => s.Segment.Role));
        Assert.Equal(Combinator.Child, ast.Steps[1].Combinator);
    }

    [Fact]
    public void Any_role_and_tech_prefix()
    {
        var ast = Ok("uia::*[name=\"x\"] >> uia::button");
        Assert.Equal("uia", ast.Steps[0].Segment.Tech);
        Assert.True(ast.Steps[0].Segment.IsAnyRole);
        Assert.Equal(new TextSpan(0, 3), ast.Steps[0].Segment.TechSpan);
        Assert.Equal(new TextSpan(5, 6), ast.Steps[0].Segment.RoleSpan);
        Assert.Equal("uia", ast.Steps[1].Segment.Tech);
        Assert.Equal("button", ast.Steps[1].Segment.Role);
    }

    [Theory]
    [InlineData("=", FilterOp.Equals)]
    [InlineData("!=", FilterOp.NotEquals)]
    [InlineData("=~", FilterOp.Regex)]
    [InlineData("*=", FilterOp.Contains)]
    [InlineData("^=", FilterOp.StartsWith)]
    [InlineData("$=", FilterOp.EndsWith)]
    public void All_operators(string op, FilterOp expected)
    {
        var filter = Assert.Single(Ok($"button[name{op}\"OK\"]").Steps[0].Segment.Filters);
        Assert.Equal("name", filter.Key);
        Assert.Equal(expected, filter.Op);
        Assert.Equal("OK", filter.Value);
        Assert.False(filter.CaseInsensitive);
    }

    [Fact]
    public void Several_filters_case_flag_and_spans()
    {
        const string text = "window[ process = \"notepad.exe\" ,name$=\" - Editor\" i ]";
        var segment = Ok(text).Steps[0].Segment;
        Assert.Equal(2, segment.Filters.Count);

        var process = segment.Filters[0];
        Assert.Equal(("process", FilterOp.Equals, "notepad.exe", false), (process.Key, process.Op, process.Value, process.CaseInsensitive));
        Assert.Equal("process", text[process.KeySpan.Start..process.KeySpan.End]);
        Assert.Equal("\"notepad.exe\"", text[process.ValueSpan.Start..process.ValueSpan.End]);

        var name = segment.Filters[1];
        Assert.Equal(("name", FilterOp.EndsWith, " - Editor", true), (name.Key, name.Op, name.Value, name.CaseInsensitive));
        Assert.Equal("name$=\" - Editor\" i", text[name.Span.Start..name.Span.End]);
        Assert.Equal(new TextSpan(0, text.Length), segment.Span);
    }

    [Fact]
    public void Case_flag_without_space()
    {
        var filter = Ok("button[name=\"ok\"i]").Steps[0].Segment.Filters[0];
        Assert.True(filter.CaseInsensitive);
    }

    [Fact]
    public void Escapes_and_unicode_in_strings()
    {
        var filter = Ok("text[name=\"say \\\"hi\\\" \\\\ äöü ß 😀\"]").Steps[0].Segment.Filters[0];
        Assert.Equal("say \"hi\" \\ äöü ß 😀", filter.Value);
    }

    [Fact]
    public void Raw_newlines_and_brackets_inside_strings_are_kept()
    {
        var filter = Ok("text[name=\"a]\nb, >> c\"]").Steps[0].Segment.Filters[0];
        Assert.Equal("a]\nb, >> c", filter.Value);
    }

    [Fact]
    public void Dotted_keys_and_identifier_characters()
    {
        var segment = Ok("my_role-2[attr.data-testid=\"x\", _k=\"\"]").Steps[0].Segment;
        Assert.Equal("my_role-2", segment.Role);
        Assert.Equal(["attr.data-testid", "_k"], segment.Filters.Select(f => f.Key));
        Assert.Equal("", segment.Filters[1].Value);
    }

    [Theory]
    [InlineData("listitem:nth(1)", 1)]
    [InlineData("listitem[name=\"x\"]:nth(42)", 42)]
    [InlineData("listitem:nth( 3 )", 3)]
    public void Nth(string text, int expected) => Assert.Equal(expected, Ok(text).Steps[0].Segment.Nth);

    [Fact]
    public void Spec_examples_parse()
    {
        Ok("window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"SaveButton\"]");
        Ok("window[process=\"notepad.exe\", name$=\" - Editor\"] >> document");
        Ok("window[aid=\"MainForm\"] > pane >> listitem[name=~\"^Rechnung \\d+$\"]:nth(1)");
        Ok("uia::window[class=\"CabinetWClass\"] >> treeitem[name=\"Dieser PC\" i]");
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("   ", 3)]
    [InlineData("[aid=\"x\"]", 0)]
    [InlineData("1window", 0)]
    [InlineData(">>", 2)]
    [InlineData("window >", 8)]
    [InlineData("window >> ", 10)]
    [InlineData("window > > button", 9)]
    [InlineData("window >>> button", 9)]
    [InlineData("window button", 7)]
    [InlineData("window [aid=\"x\"]", 7)]
    [InlineData("window[", 7)]
    [InlineData("window[]", 7)]
    [InlineData("window[aid i]", 11)]
    [InlineData("window[aid ]x", 12)]
    [InlineData("window[aid=]", 11)]
    [InlineData("window[aid=x]", 11)]
    [InlineData("window[aid ~ \"x\"]", 11)]
    [InlineData("window[aid=\"x\"", 14)]
    [InlineData("window[aid=\"x\" j]", 15)]
    [InlineData("window[aid=\"x\" ii]", 15)]
    [InlineData("window[aid=\"x\",]", 15)]
    [InlineData("window[aid=\"x\"] [name=\"y\"]", 16)]
    [InlineData("window[.aid=\"x\"]", 7)]
    [InlineData("window[a..b=\"x\"]", 9)]
    [InlineData("uia::", 5)]
    [InlineData("uia::[aid=\"x\"]", 5)]
    [InlineData("uia:button", 3)]
    [InlineData("listitem:", 8)]
    [InlineData("listitem:first", 8)]
    [InlineData("listitem:nth()", 13)]
    [InlineData("listitem:nth(x)", 13)]
    [InlineData("listitem:nth(-1)", 13)]
    [InlineData("listitem:nth(1", 14)]
    [InlineData("listitem:nth(1):nth(2)", 15)]
    public void Syntax_errors_report_their_position(string text, int start) =>
        Assert.Equal(start, Fails(text).Span.Start);

    [Fact]
    public void Unterminated_string_spans_to_the_end()
    {
        var error = Fails("window[name=\"abc");
        Assert.Equal(new TextSpan(12, 16), error.Span);
        Assert.Contains("Unterminated string", error.Message);
    }

    [Theory]
    [InlineData("text[name=~\"^Rechnung \\d+$\"]", "^Rechnung \\d+$")]
    [InlineData("text[name=\"a\\nb\"]", "a\\nb")]
    [InlineData("text[name=\"C:\\Temp\\\\\"]", "C:\\Temp\\")]
    public void Other_backslash_sequences_are_kept_literally(string text, string expected) =>
        Assert.Equal(expected, Ok(text).Steps[0].Segment.Filters[0].Value);

    [Theory]
    [InlineData("text[name=\"a\\")]
    [InlineData("text[name=\"a\\\"]")]
    public void Backslash_before_the_closing_quote_escapes_it(string text) =>
        Assert.Equal(10, Fails(text).Span.Start);

    [Theory]
    [InlineData("listitem:nth(0)")]
    [InlineData("listitem:nth(99999999999)")]
    public void Nth_must_be_a_positive_int(string text) => Assert.Contains("nth", Fails(text).Message);

    [Fact]
    public void Errors_name_what_was_expected()
    {
        var error = Fails("window[aid=\"x\" name=\"y\"]");
        Assert.Contains("','", error.Expected!);
        Assert.Contains("']'", error.Expected!);
        Assert.Contains("found 'n'", error.Message);

        var space = Fails("window button");
        Assert.Contains("'>'", space.Expected!);
        Assert.Contains("'>>'", space.Expected!);
    }

    [Fact]
    public void Null_text_is_rejected() => Assert.Throws<ArgumentNullException>(() => SelectorParser.Parse(null!));
}
