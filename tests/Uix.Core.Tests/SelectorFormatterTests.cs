using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests;

public class SelectorFormatterTests
{
    private static readonly DriverRegistry s_drivers = new([new FakeDriver(new FakeNode("pane"))], "uia");

    private static string Canonical(string text)
    {
        var parsed = SelectorParser.Parse(text);
        Assert.True(parsed.Success, parsed.Error?.Message);
        return SelectorFormatter.Format(parsed.Ast!, s_drivers);
    }

    [Theory]
    [InlineData("window", "window")]
    [InlineData("  window>button  ", "window > button")]
    [InlineData(">>button", ">> button")]
    [InlineData("window>>pane>button", "window >> pane > button")]
    [InlineData("Button[AID=\"Save\"]", "button[aid=\"Save\"]")]
    [InlineData("UIA::window >> uia::button", "window >> button")]
    [InlineData("*[name =\"x\"i]", "*[name=\"x\" i]")]
    [InlineData("listitem:nth( 2 )", "listitem:nth(2)")]
    [InlineData("MyRole[Data.TestId=\"x\"]", "myrole[data.testid=\"x\"]")]
    public void Produces_the_canonical_form(string input, string expected) => Assert.Equal(expected, Canonical(input));

    [Fact]
    public void Keys_follow_the_vocabulary_order_then_alphabetical()
    {
        Assert.Equal(
            "button[aid=\"a\", name=\"n\", class=\"c\", fw=\"f\", process=\"p\", alpha=\"y\", zeta=\"z\"]",
            Canonical("button[zeta=\"z\", process=\"p\", class=\"c\", alpha=\"y\", fw=\"f\", name=\"n\", aid=\"a\"]"));
    }

    [Fact]
    public void Duplicate_keys_keep_their_relative_order()
    {
        Assert.Equal("text[name^=\"A\", name$=\"Z\"]", Canonical("text[name^=\"A\", name$=\"Z\"]"));
        Assert.Equal("text[name$=\"Z\", name^=\"A\"]", Canonical("text[name$=\"Z\", name^=\"A\"]"));
    }

    [Fact]
    public void All_operators_and_escapes()
    {
        Assert.Equal(
            "text[name=\"a\", name!=\"b\", name=~\"^c\\d$\", name*=\"\\\"q\\\"\", name^=\"e\", name$=\"f\" i]",
            Canonical("text[name=\"a\",name!=\"b\",name=~\"^c\\\\d$\",name*=\"\\\"q\\\"\",name^=\"e\",name$=\"f\" i]"));
    }

    [Fact]
    public void Tech_prefix_is_kept_when_it_is_not_redundant()
    {
        var other = new DriverRegistry([new FakeDriver(new FakeNode("pane")), new FakeDriver(new FakeNode("pane"), "cdp")], "uia");
        var ast = SelectorParser.Parse("window >> cdp::button >> cdp::text >> uia::pane").Ast!;
        Assert.Equal("window >> cdp::button >> text >> uia::pane", SelectorFormatter.Format(ast, other));
    }

    [Fact]
    public void Without_registry_roles_and_keys_stay_as_written_and_keep_order()
    {
        var ast = SelectorParser.Parse("Button[Name=\"x\", Aid=\"y\"]").Ast!;
        Assert.Equal("Button[Name=\"x\", Aid=\"y\"]", SelectorFormatter.Format(ast));
    }

    [Fact]
    public void Segments_are_formatted_individually()
    {
        var ast = SelectorParser.Parse("window[process=\"a.exe\"] >> Button[name=\"OK\"]:nth(1)").Ast!;
        Assert.Equal(["window[process=\"a.exe\"]", "button[name=\"OK\"]:nth(1)"], SelectorFormatter.FormatSegments(ast, s_drivers));
    }

    [Theory]
    [InlineData("window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"SaveButton\"]")]
    [InlineData("window[process=\"notepad.exe\", name$=\" - Editor\"] >> document")]
    [InlineData("window[aid=\"MainForm\"] > pane >> listitem[name=~\"^Rechnung \\d+$\"]:nth(1)")]
    [InlineData("uia::window[class=\"CabinetWClass\"] >> treeitem[name=\"Dieser PC\" i]")]
    [InlineData(">> *[name=\"line1\nline2 \\\\ \\\"x\\\"\"]")]
    [InlineData("text[name=\"C:\\Temp\\\\\", name=\"a\\\\\\\\b\"]")]
    public void Formatting_is_idempotent_and_round_trips(string text)
    {
        var once = Canonical(text);
        Assert.Equal(once, Canonical(once));
        var original = SelectorParser.Parse(text).Ast!;
        var reparsed = SelectorParser.Parse(once).Ast!;
        Assert.Equal(original.Steps.Select(s => s.Combinator), reparsed.Steps.Select(s => s.Combinator));
        Assert.Equal(
            original.Steps.SelectMany(s => s.Segment.Filters).Select(f => f.Value).Order(StringComparer.Ordinal),
            reparsed.Steps.SelectMany(s => s.Segment.Filters).Select(f => f.Value).Order(StringComparer.Ordinal));
    }
}
