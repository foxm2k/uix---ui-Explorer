using System.Globalization;
using System.Text;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Mcp;

/// <summary>
/// Compact, line-based text of tool results for language models (SPEC §7.2): everything an agent needs for the next call
/// (elementIds, roles, names, counts, pagination hints), long values shortened. The full JSON is the structured content.
/// </summary>
internal static class ToolText
{
    public const int MaxNameLength = 80;
    public const int MaxValueLength = 200;

    /// <summary><c>e:42 button "OK" aid="OkButton" class="Button" rect=10,20,80,24 notepad.exe pid=1234 children</c></summary>
    public static string Node(NodeSummary n)
    {
        var line = new StringBuilder();
        // Elements of other drivers carry their tech (SPEC-PHASE3 §9): e:42 cdp:input …
        line.Append(n.ElementId).Append(' ');
        if (!string.Equals(n.Tech, "uia", StringComparison.OrdinalIgnoreCase))
        {
            line.Append(n.Tech).Append(':');
        }

        line.Append(n.Role);
        if (!string.IsNullOrEmpty(n.Name))
        {
            line.Append(' ').Append(Quote(n.Name, MaxNameLength));
        }

        if (!string.IsNullOrEmpty(n.AutomationId))
        {
            line.Append(" aid=").Append(Quote(n.AutomationId, MaxNameLength));
        }

        if (!string.IsNullOrEmpty(n.ClassName))
        {
            line.Append(" class=").Append(Quote(n.ClassName, MaxNameLength));
        }

        if (n.Rect is { } r)
        {
            line.Append(CultureInfo.InvariantCulture, $" rect={r.X},{r.Y},{r.Width},{r.Height}");
        }

        if (n.IsOffscreen)
        {
            line.Append(" offscreen");
        }

        line.Append(' ').Append(n.Process ?? "?").Append(CultureInfo.InvariantCulture, $" pid={n.Pid}");
        if (n.HasChildren == true)
        {
            line.Append(" children");
        }

        if (n.AlternateTechs is { Count: > 0 } alternates)
        {
            line.Append(" also:").Append(string.Join(',', alternates)); // inspect with uix_element_from_point { tech }
        }

        return line.ToString();
    }

    /// <summary>
    /// <c>Drivers: uia ready, msaa ready, cdp unavailable (No CDP endpoint …)</c> from <c>system.hello</c>; a daemon without
    /// <c>driverStatus</c> lists only its ready drivers.
    /// </summary>
    public static string Drivers(HelloResult hello)
    {
        var statuses = hello.DriverStatus
            ?? hello.Drivers.Select(d => new DriverStatus { Tech = d, State = DriverState.Ready }).ToArray();
        return "Drivers: " + string.Join(", ", statuses.Select(s =>
        {
            var state = s.State switch
            {
                DriverState.Ready => "ready",
                DriverState.Disabled => "disabled",
                _ => "unavailable",
            };
            return s.State != DriverState.Ready && !string.IsNullOrEmpty(s.Detail)
                ? $"{s.Tech} {state} ({Shorten(s.Detail, MaxValueLength)})"
                : $"{s.Tech} {state}";
        })) + ".";
    }

    /// <summary><c>window "App" &gt; pane &gt; button "OK"</c>, without the desktop root.</summary>
    public static string Path(IReadOnlyList<NodeSummary> path)
    {
        if (path.Count == 0)
        {
            return "(unknown)";
        }

        return string.Join(" > ", path.Skip(path.Count > 1 ? 1 : 0)
            .Select(n => string.IsNullOrEmpty(n.Name) ? n.Role : $"{n.Role} {Quote(n.Name, 40)}"));
    }

    /// <summary>One line per diagnostic, with the position in the text.</summary>
    public static void Diagnostics(StringBuilder text, IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var d in diagnostics)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"{(d.Severity == DiagnosticSeverity.Error ? "error" : "warning")} {d.Code} at {d.Start}-{d.End}: {d.Message}").AppendLine();
        }
    }

    /// <summary>The selector with a caret line under the diagnostic's position (single-line selectors only).</summary>
    public static void Caret(StringBuilder text, string selector, Diagnostic diagnostic)
    {
        if (selector.Contains('\n', StringComparison.Ordinal) || selector.Length > 300)
        {
            return;
        }

        var start = Math.Clamp(diagnostic.Start, 0, selector.Length);
        var width = Math.Max(1, Math.Min(diagnostic.End, selector.Length) - start);
        text.Append("  ").AppendLine(selector);
        text.Append("  ").Append(' ', start).Append('^', width).AppendLine();
    }

    public static string Quote(string value, int max)
    {
        value = value.ReplaceLineEndings(" ");
        if (value.Length > max)
        {
            value = Cut(value, max - 1) + "…";
        }

        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    public static string Shorten(string value, int max)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length <= max ? value : Cut(value, max - 1) + $"… ({value.Length} chars)";
    }

    /// <summary>The first <paramref name="length"/> UTF-16 units, one less if that would split a surrogate pair.</summary>
    internal static string Cut(string value, int length) =>
        length > 0 && length < value.Length && char.IsHighSurrogate(value[length - 1]) ? value[..(length - 1)] : value[..length];

    /// <summary>Protocol error name, e.g. <c>ElementStale</c>.</summary>
    public static string ErrorName(int code) =>
        ProtocolMethods.ErrorCodes.FirstOrDefault(e => e.Value == code).Key ?? $"Error {code}";

    public static string Plural(int count, string singular, string? plural = null) =>
        count == 1 ? $"1 {singular}" : string.Create(CultureInfo.InvariantCulture, $"{count} {plural ?? singular + "s"}");
}
