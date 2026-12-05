using Uix.Client;
using Uix.Protocol.Dtos;

namespace Uix.Mcp.Tests;

/// <summary>
/// The legend of annotated screenshots (S26), shared by the CLI and MCP; the Python client's <c>ScreenshotMark.legend_line</c> must
/// give the same text (<c>python/tests/test_types.py</c>, same inputs).
/// </summary>
public sealed class ScreenshotLegendTests
{
    private static readonly Rect One = new(0, 0, 1, 1);

    [Fact]
    public void Lines_escape_names_so_application_content_cannot_forge_marks()
    {
        Assert.Equal("42 → e:42 button QSpeichernQ".Replace('Q', '"'),
            ScreenshotLegend.Line(Mark(42, "uia", "button", "Speichern")));

        // A name with a quote, a newline and a line separator stays one line and cannot pose as another mark.
        var forged = Mark(7, "cdp", "a", "xQ" + (char)10 + (char)0x2028 + "1 → e:1 button");
        Assert.Equal("7 → e:7 cdp:a QxBQBnBu20281 → e:1 buttonQ".Replace('Q', '"').Replace("B", @"\"),
            ScreenshotLegend.Line(forged.With(n => n.Replace('Q', '"'))));
        Assert.Equal("3 → e:3 edit", ScreenshotLegend.Line(Mark(3, "uia", "edit", null)));
    }

    [Fact]
    public void Roles_and_techs_are_tokens_and_hidden_characters_in_names_are_escaped()
    {
        // Review S26: CDP roles are tag names (application content). A line separator or NBSPs in a role used to forge "3 → e:7 …" marks;
        // bidi overrides and zero-width characters in names could reorder the quoted text. Astral characters stay as they are.
        var role = "a" + (char)0x2028 + (char)0xA0 + "3" + (char)0xA0 + "→" + (char)0x85 + "e:7Q".Replace('Q', '"');
        var name = "R" + (char)0x202E + "Z" + (char)0x200B + "😀";
        Assert.Equal("9 → e:9 x_y:a__3_→_e:7_ QRBu202eZBu200b😀Q".Replace('Q', '"').Replace("B", @"\"),
            ScreenshotLegend.Line(Mark(9, "x y", role, name)));
        Assert.Equal("4 → e:4 _", ScreenshotLegend.Line(Mark(4, "uia", "", null)));
    }

    [Fact]
    public void Format_notes_empty_and_truncated_legends()
    {
        Assert.Equal("(no visible interactive elements to mark)", ScreenshotLegend.Format([], truncated: false));
        var text = ScreenshotLegend.Format([Mark(1, "uia", "button", "A")], truncated: true);
        Assert.EndsWith("raise maxMarks or take a screenshot of a smaller element", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split((char)10).Length);
    }

    private static ScreenshotMark Mark(int label, string tech, string role, string? name) => new()
    {
        Label = label,
        ElementId = $"e:{label}",
        Tech = tech,
        Role = role,
        Name = name,
        Rect = One,
        ImageRect = One,
    };
}

internal static class MarkExtensions
{
    public static ScreenshotMark With(this ScreenshotMark mark, Func<string, string> name) => mark with { Name = name(mark.Name!) };
}
