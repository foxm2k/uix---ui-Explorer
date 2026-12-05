using System.Globalization;
using System.Text;
using Uix.Protocol.Dtos;

namespace Uix.Client;

/// <summary>
/// Text legend of an annotated screenshot (SPEC-PHASE5 §5.6), shared by the CLI and the MCP server: one line per mark,
/// <c>42 → e:42 button "Speichern"</c> (tech prefix if not uia; the name escaped like in snapshots so it stays on one line).
/// </summary>
public static class ScreenshotLegend
{
    public static string Line(ScreenshotMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"{mark.Label} → {mark.ElementId} ");
        if (!string.Equals(mark.Tech, "uia", StringComparison.OrdinalIgnoreCase))
        {
            line.Append(Token(mark.Tech)).Append(':');
        }

        line.Append(Token(mark.Role));
        if (mark.Name is { Length: > 0 } name)
        {
            line.Append(" \"").Append(Escape(name)).Append('"');
        }

        return line.ToString();
    }

    /// <summary>All lines, newline-separated; with a note when marks were left out.</summary>
    public static string Format(IReadOnlyList<ScreenshotMark> marks, bool truncated)
    {
        ArgumentNullException.ThrowIfNull(marks);
        var lines = marks.Select(Line).ToList();
        if (marks.Count == 0)
        {
            lines.Add("(no visible interactive elements to mark)");
        }

        if (truncated)
        {
            lines.Add("… more interactive elements than marks; raise maxMarks or take a screenshot of a smaller element");
        }

        return string.Join('\n', lines);
    }

    private static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            _ = c switch
            {
                '"' => builder.Append(@"\"""),
                '\\' => builder.Append(@"\\"),
                '\n' => builder.Append(@"\n"),
                '\r' => builder.Append(@"\r"),
                '\t' => builder.Append(@"\t"),
                _ when IsHidden(c) => builder.Append(CultureInfo.InvariantCulture, $@"\u{(int)c:x4}"),
                _ => builder.Append(c),
            };
        }

        return builder.ToString();
    }

    /// <summary>
    /// Roles and techs are open strings (CDP: tag names, i.e. application content): quotes, backslashes, white space, control, format
    /// and separator characters become '_', so a role cannot start a new line or a fake mark (the daemon's <c>SnapshotRenderer.Token</c>
    /// rule, without its length cap).
    /// </summary>
    private static string Token(string value)
    {
        if (value.Length == 0)
        {
            return "_";
        }

        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is '"' or '\\' || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    /// <summary>Escaped as <c>\uXXXX</c>: control, format (bidi overrides, zero width) and line/paragraph separators.</summary>
    private static bool IsHidden(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator;
}
