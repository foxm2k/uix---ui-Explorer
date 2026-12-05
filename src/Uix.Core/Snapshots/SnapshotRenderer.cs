using System.Globalization;
using System.Text;

namespace Uix.Core.Snapshots;

/// <summary>A shown node of a rendered snapshot (the structured twin of its text line).</summary>
public sealed record RenderedNode(
    SnapshotElement Element, string? ElementId, int Depth, string? Name, string? Value, IReadOnlyList<string> States);

/// <param name="Text">The snapshot text (SPEC-PHASE5 §5.2), lines separated by <c>\n</c>.</param>
/// <param name="Total">Nodes after compaction.</param>
public sealed record RenderedSnapshot(string Text, IReadOnlyList<RenderedNode> Nodes, int Total, bool Truncated);

/// <summary>
/// Text format of a snapshot (SPEC-PHASE5 §5.2) with the budgets of §5.3:
/// <c>{indent}{tech:}{role} "{name}" e:N {attributes} {states} {process}</c>, two spaces per level, a tech prefix if the tech is not
/// uia, roles and techs as <see cref="Token"/>, names and values shortened to <see cref="MaxTextLength"/> and escaped so that
/// application content can never forge a line (<c>\"</c>, <c>\\</c>, <c>\n</c>, <c>\r</c>, <c>\t</c>, <c>\uXXXX</c> for other
/// control, format and line-separator characters).
/// </summary>
public static class SnapshotRenderer
{
    public const int MaxTextLength = 80;

    /// <summary>The longest element id (<c>e:</c> plus an int), for budget checks before an id is assigned.</summary>
    private const string IdProbe = "e:2147483647";

    /// <summary>Characters kept free for the truncation line.</summary>
    internal const int TruncationReserve = 120;

    /// <summary>Gives an element its id: called for interactive elements and the root (<c>force</c> = false) and for elements a hint
    /// line refers to (<c>force</c> = true); <c>null</c> = no id.</summary>
    public delegate string? IdAssigner(SnapshotElement element, bool force);

    private static readonly (SnapshotStates State, string Name)[] s_states =
    [
        (SnapshotStates.Disabled, "disabled"), (SnapshotStates.Checked, "checked"), (SnapshotStates.Selected, "selected"),
        (SnapshotStates.Expanded, "expanded"), (SnapshotStates.Collapsed, "collapsed"), (SnapshotStates.Focused, "focused"),
        (SnapshotStates.Offscreen, "offscreen"), (SnapshotStates.ReadOnly, "readonly"), (SnapshotStates.Password, "password"),
    ];

    public static RenderedSnapshot Render(CompactNode root, int maxNodes, int maxChars, IdAssigner assignId)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(assignId);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNodes, 1);
        var total = root.Count();
        var text = new StringBuilder();
        var nodes = new List<RenderedNode>();
        var budget = Math.Max(0, maxChars - TruncationReserve);

        // An id names one line only: a driver that gives two elements the same identity (UIA's MSAA proxy gives simple list items
        // the id of their list) must not make a line look addressable when its id acts on another element.
        var shownIds = new HashSet<string>(StringComparer.Ordinal);

        // Pre-order with explicit stack; a frame after its children emits the "… N more" line of a shortened list.
        var stack = new Stack<Frame>();
        stack.Push(new Frame(root, 0, null, null, false));
        Frame? firstMissing = null;
        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            if (frame.Closing)
            {
                var omitted = OmittedLine(frame, assignId);
                if (text.Length + omitted.Length + 1 > budget)
                {
                    return Finish(TruncatedLine(total - nodes.Count, frame.Node, assignId));
                }

                text.Append(omitted).Append('\n');
                continue;
            }

            if (nodes.Count >= maxNodes)
            {
                firstMissing = frame;
                break;
            }

            // The budget is checked with the longest possible id before the real one is assigned: a line that does not fit must not
            // register its element (registry slots are an LRU).
            var element = frame.Node.Element;
            var wantsId = element.IsInteractive || frame.Depth == 0;
            if (nodes.Count > 0 && text.Length + Line(element, wantsId ? IdProbe : null, frame.Depth, frame.ParentProcess, out _).Length + 1 > budget)
            {
                firstMissing = frame;
                break;
            }

            var id = wantsId ? assignId(element, frame.Depth == 0) : null;
            if (id is not null && !shownIds.Add(id))
            {
                id = null;
            }

            var line = Line(element, id, frame.Depth, frame.ParentProcess, out var rendered);

            text.Append(line).Append('\n');
            nodes.Add(rendered);
            if (frame.Node.Omitted > 0)
            {
                stack.Push(frame with { Closing = true });
            }

            var process = element.Process ?? frame.ParentProcess;
            for (var i = frame.Node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(new Frame(frame.Node.Children[i], frame.Depth + 1, process, frame.Node, false));
            }
        }

        return firstMissing is null
            ? Finish(null)
            : Finish(TruncatedLine(total - nodes.Count, ContinuationOf(firstMissing), assignId));

        RenderedSnapshot Finish(string? truncatedLine)
        {
            if (truncatedLine is not null)
            {
                text.Append(truncatedLine).Append('\n');
            }

            return new RenderedSnapshot(text.ToString().TrimEnd('\n'), nodes, total, truncatedLine is not null);
        }
    }

    /// <summary>Escapes and shortens a name or value for a snapshot line (without the quotes).</summary>
    public static string Quote(string value) => Escape(Shorten(value));

    /// <summary>Shortens to <see cref="MaxTextLength"/> UTF-16 units (never inside a surrogate pair), with "…" if cut.</summary>
    public static string Shorten(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length <= MaxTextLength)
        {
            return value;
        }

        var cut = MaxTextLength - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return string.Concat(value.AsSpan(0, cut), "…");
    }

    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var replacement = c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when IsHidden(c) => string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"),
                _ => null,
            };
            if (replacement is null)
            {
                builder?.Append(c);
                continue;
            }

            builder ??= new StringBuilder(value, 0, i, value.Length + 8);
            builder.Append(replacement);
        }

        return builder?.ToString() ?? value;
    }

    /// <summary>Longest role or tech in a line (custom tag names are application content).</summary>
    public const int MaxTokenLength = 40;

    /// <summary>
    /// Roles and techs are open strings, for CDP even application content (tag names): characters of <see cref="IsTokenBreaker"/>
    /// become '_', so a role can never forge a line, an id or a quote; longer than <see cref="MaxTokenLength"/> → cut with "…".
    /// </summary>
    public static string Token(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return "_";
        }

        var length = value.Length;
        var cut = false;
        if (length > MaxTokenLength)
        {
            length = char.IsHighSurrogate(value[MaxTokenLength - 1]) ? MaxTokenLength - 1 : MaxTokenLength;
            cut = true;
        }

        var chars = value.ToCharArray(0, length);
        for (var i = 0; i < chars.Length; i++)
        {
            if (IsTokenBreaker(chars[i]))
            {
                chars[i] = '_';
            }
        }

        return cut ? new string(chars) + "…" : new string(chars);
    }

    /// <summary>
    /// Characters a role/tech token never contains: quotes, backslashes, white space and control, format (bidi, zero width) and
    /// line/paragraph separators. The same rule as <c>Uix.Client.ScreenshotLegend</c> and the Python legend.
    /// </summary>
    public static bool IsTokenBreaker(char c) =>
        c is '"' or '\\' || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>
    /// Characters escaped as <c>\uXXXX</c> in names and values: control, format (bidi overrides, zero width) and line/paragraph
    /// separators (they end a line in many readers).
    /// </summary>
    public static bool IsHidden(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator;

    private static string Line(SnapshotElement element, string? id, int depth, string? parentProcess, out RenderedNode rendered)
    {
        var line = new StringBuilder();
        line.Append(' ', depth * 2);

        // SPEC-PHASE5 §5.2: every element of another driver than UIA carries its tech (also below a cdp/msaa root).
        if (!string.Equals(element.Tech, "uia", StringComparison.OrdinalIgnoreCase))
        {
            line.Append(Token(element.Tech)).Append(':');
        }

        line.Append(Token(element.Role));
        var name = string.IsNullOrEmpty(element.Name) ? null : Shorten(element.Name);
        if (name is not null)
        {
            line.Append(" \"").Append(Escape(name)).Append('"');
        }

        if (id is not null)
        {
            line.Append(' ').Append(id);
        }

        if (name is null && !string.IsNullOrEmpty(element.LabeledBy))
        {
            line.Append(" labeledby=\"").Append(Quote(element.LabeledBy)).Append('"');
        }

        var value = element.Value is null ? null : Shorten(element.Value);
        if (value is not null)
        {
            line.Append(" value=\"").Append(Escape(value)).Append('"');
        }

        var states = s_states.Where(s => (element.States & s.State) != 0).Select(s => s.Name).ToArray();
        foreach (var state in states)
        {
            line.Append(' ').Append(state);
        }

        if (element.Process is { Length: > 0 } process && (depth == 0 || !string.Equals(process, parentProcess, StringComparison.OrdinalIgnoreCase)))
        {
            line.Append(' ').Append(Token(process));
        }

        rendered = new RenderedNode(element, id, depth, name, value, states);
        return line.ToString();
    }

    private static string OmittedLine(Frame frame, IdAssigner assignId)
    {
        var line = new StringBuilder();
        line.Append(' ', (frame.Depth + 1) * 2)
            .Append(CultureInfo.InvariantCulture, $"… {frame.Node.Omitted} more {Token(frame.Node.OmittedRole ?? "item")}");
        if (assignId(frame.Node.Element, true) is { } id)
        {
            line.Append(" in ").Append(id);
        }

        return line.ToString();
    }

    /// <summary>Where to continue: the parent of the first missing node, or the node itself when its parent is the root.</summary>
    private static CompactNode ContinuationOf(Frame missing) =>
        missing.Parent is { } parent && missing.Depth > 1 ? parent : missing.Node;

    private static string TruncatedLine(int remaining, CompactNode continuation, IdAssigner assignId)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"… truncated: {Math.Max(remaining, 0)} more nodes");
        return assignId(continuation.Element, true) is { } id
            ? line + $"; call again with elementId={id} for the subtree"
            : line;
    }

    private sealed record Frame(CompactNode Node, int Depth, string? ParentProcess, CompactNode? Parent, bool Closing);
}
