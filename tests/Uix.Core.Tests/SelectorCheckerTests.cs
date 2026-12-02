using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

public class SelectorCheckerTests
{
    private static readonly DriverRegistry s_drivers = new([new FakeDriver(new FakeNode("pane"))], "uia");

    private static IReadOnlyList<SelectorDiagnostic> Check(string text, DriverRegistry? drivers = null)
    {
        var parsed = SelectorParser.Parse(text);
        Assert.True(parsed.Success, parsed.Error?.Message);
        return SelectorChecker.Check(parsed.Ast!, drivers ?? s_drivers);
    }

    [Theory]
    [InlineData("window[process=\"a.exe\"] >> button[aid=\"x\", name=~\"^OK$\"]:nth(1)")]
    [InlineData("WINDOW[AID=\"x\"]")]
    [InlineData("uia::*")]
    public void Valid_selectors_have_no_diagnostics(string text) => Assert.Empty(Check(text));

    [Fact]
    public void Unknown_role_is_a_warning_at_the_role()
    {
        const string text = "window >> fancybutton";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal((DiagnosticSeverity.Warning, DiagnosticCodes.UnknownRole), (diagnostic.Severity, diagnostic.Code));
        Assert.Equal("fancybutton", text[diagnostic.Span.Start..diagnostic.Span.End]);
    }

    [Fact]
    public void Unknown_key_is_an_error_at_the_key()
    {
        const string text = "button[aid=\"x\", label=\"y\"]";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal((DiagnosticSeverity.Error, DiagnosticCodes.UnknownKey), (diagnostic.Severity, diagnostic.Code));
        Assert.Equal("label", text[diagnostic.Span.Start..diagnostic.Span.End]);
        Assert.Contains("aid, name, labeledby, class, fw, process", diagnostic.Message);
    }

    [Fact]
    public void Unknown_tech_is_UnsupportedTech()
    {
        const string text = "window >> cdp::button[label=\"x\"]";
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal((DiagnosticSeverity.Error, DiagnosticCodes.UnsupportedTech), (diagnostic.Severity, diagnostic.Code));
        Assert.Equal("cdp", text[diagnostic.Span.Start..diagnostic.Span.End]);
    }

    [Fact]
    public void Switching_tech_needs_a_driver_that_can_attach_to_the_previous_one()
    {
        var two = new DriverRegistry([new FakeDriver(new FakeNode("pane")), new FakeDriver(new FakeNode("pane"), "cdp")], "uia");
        var diagnostic = Assert.Single(Check("window >> cdp::button", two));
        Assert.Equal(DiagnosticCodes.UnsupportedTech, diagnostic.Code);
        Assert.Contains("not supported", diagnostic.Message);
    }

    [Theory]
    [InlineData("text[name=~\"(unclosed\"]")]
    [InlineData("text[name=~\"[a-\"]")]
    [InlineData("text[name=~\"a{2,1}\"]")]
    public void Invalid_regex_is_an_error_at_the_value(string text)
    {
        var diagnostic = Assert.Single(Check(text));
        Assert.Equal((DiagnosticSeverity.Error, DiagnosticCodes.InvalidRegex), (diagnostic.Severity, diagnostic.Code));
        Assert.StartsWith("\"", text[diagnostic.Span.Start..diagnostic.Span.End]);
        Assert.EndsWith("\"", text[diagnostic.Span.Start..diagnostic.Span.End]);
    }

    [Fact]
    public void Diagnostics_are_sorted_by_position()
    {
        var diagnostics = Check("foo[bad=\"1\"] >> bar[name=~\"(\"]");
        Assert.Equal([DiagnosticCodes.UnknownRole, DiagnosticCodes.UnknownKey, DiagnosticCodes.UnknownRole, DiagnosticCodes.InvalidRegex],
            diagnostics.Select(d => d.Code));
        Assert.Equal(diagnostics.OrderBy(d => d.Span.Start).Select(d => d.Span), diagnostics.Select(d => d.Span));
    }

    [Fact]
    public void Analyze_combines_parse_check_and_canonical_text()
    {
        var ok = SelectorEngine.Analyze("Window[AID=\"x\"]", s_drivers);
        Assert.True(ok.Ok);
        Assert.Equal("window[aid=\"x\"]", ok.Canonical);
        Assert.Empty(ok.Diagnostics);

        var syntax = SelectorEngine.Analyze("window[", s_drivers);
        Assert.False(syntax.Ok);
        Assert.Null(syntax.Ast);
        Assert.Null(syntax.Canonical);
        Assert.Equal(DiagnosticCodes.SyntaxError, Assert.Single(syntax.Diagnostics).Code);

        var semantic = SelectorEngine.Analyze("window[label=\"x\"] >> gizmo", s_drivers);
        Assert.False(semantic.Ok);
        Assert.NotNull(semantic.Ast);
        Assert.Equal("window[label=\"x\"] >> gizmo", semantic.Canonical);
        Assert.Equal(2, semantic.Diagnostics.Count);

        var warningOnly = SelectorEngine.Analyze("gizmo", s_drivers);
        Assert.True(warningOnly.Ok); // warnings do not block evaluation
    }
}
