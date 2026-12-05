using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Core.Snapshots;

/// <summary>
/// Compaction of a captured subtree for language models (SPEC-PHASE5 §5.1). Pure and driver-neutral:
/// <list type="bullet">
/// <item>The root always stays.</item>
/// <item>Interactive elements stay (with their kept children).</item>
/// <item>Named non-interactive containers stay as structure (groups, dialogs, tabs, headings).</item>
/// <item>Unnamed non-interactive containers are transparent: without kept descendants they vanish, otherwise their kept children
///   take their place (one child is hoisted; several are spliced in order, so wrappers like unnamed panes or divs cost no line).</item>
/// <item>A non-interactive leaf stays only with a name that is neither its parent's nor that of a kept sibling (button text,
///   labels repeated by the control).</item>
/// <item>Offscreen elements vanish with their subtree unless <c>includeOffscreen</c>.</item>
/// <item>More than <see cref="ListThreshold"/> kept children: the first <see cref="ListHead"/> stay, the rest is counted.</item>
/// </list>
/// </summary>
public static class SnapshotCompactor
{
    public const int ListThreshold = 50;
    public const int ListHead = 20;

    public static CompactNode Compact(SnapshotElement root, bool includeOffscreen)
    {
        ArgumentNullException.ThrowIfNull(root);
        var node = new CompactNode(root);
        node.Children.AddRange(KeptChildren(root, includeOffscreen));
        Shorten(node);
        return node;
    }

    private static List<CompactNode> KeptChildren(SnapshotElement parent, bool includeOffscreen)
    {
        var kept = new List<CompactNode>();
        foreach (var child in parent.Children)
        {
            kept.AddRange(Visit(child, includeOffscreen));
        }

        return RemoveRedundantText(kept, parent);
    }

    private static IEnumerable<CompactNode> Visit(SnapshotElement element, bool includeOffscreen)
    {
        if (element.IsOffscreen && !includeOffscreen)
        {
            return [];
        }

        var children = KeptChildren(element, includeOffscreen);
        if (element.IsInteractive || (HasName(element) && children.Count > 0))
        {
            var node = new CompactNode(element);
            node.Children.AddRange(children);
            Shorten(node);
            return [node];
        }

        if (children.Count == 0)
        {
            return HasName(element) ? [new CompactNode(element)] : [];
        }

        return children; // unnamed container: its children take its place
    }

    /// <summary>A non-interactive leaf that repeats the parent's name or a kept sibling's name says nothing new.</summary>
    private static List<CompactNode> RemoveRedundantText(List<CompactNode> children, SnapshotElement parent)
    {
        if (children.Count == 0)
        {
            return children;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Normalize(parent.Name) is { } parentName)
        {
            names.Add(parentName);
        }

        foreach (var child in children)
        {
            if (!IsPlainText(child) && Normalize(child.Element.Name) is { } name)
            {
                names.Add(name);
            }
        }

        return names.Count == 0
            ? children
            : children.Where(c => !IsPlainText(c) || Normalize(c.Element.Name) is not { } n || !names.Contains(n)).ToList();
    }

    private static bool IsPlainText(CompactNode node) => !node.Element.IsInteractive && node.Children.Count == 0;

    private static void Shorten(CompactNode node)
    {
        if (node.Children.Count <= ListThreshold)
        {
            return;
        }

        var rest = node.Children.Skip(ListHead).ToArray();
        node.OmittedRole = rest.GroupBy(c => c.Element.Role, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => Array.FindIndex(rest, c => c.Element.Role == g.Key))
            .First().Key;
        node.Omitted = rest.Length;
        node.Children.RemoveRange(ListHead, rest.Length);
    }

    private static bool HasName(SnapshotElement element) => !string.IsNullOrWhiteSpace(element.Name);

    /// <summary>
    /// Trimmed, whitespace collapsed, access-key markers removed (<c>_Name:</c> of a WPF label, <c>&amp;Save</c> of Win32 = the same
    /// text as <c>Name:</c>/<c>Save</c>); <c>null</c> if empty.
    /// </summary>
    internal static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var builder = new System.Text.StringBuilder(collapsed.Length);
        for (var i = 0; i < collapsed.Length; i++)
        {
            if (collapsed[i] is '_' or '&' && i + 1 < collapsed.Length && char.IsLetterOrDigit(collapsed[i + 1]))
            {
                continue;
            }

            builder.Append(collapsed[i]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Adds OCR text lines (SPEC-PHASE5 §5.1) that no element in the same place already names: each line goes below the deepest
    /// element whose rectangle contains the line's centre (the root otherwise), after its other children. A line counts as named
    /// when an element whose rectangle overlaps it has a name, value or label equal to, containing or contained in the line's
    /// text, or similar to it (fuzzy score ≥ <paramref name="similarity"/>). Lines over a password field are always dropped.
    /// </summary>
    /// <returns>The lines that were added.</returns>
    public static IReadOnlyList<SnapshotElement> MergeOcrLines(SnapshotElement root, IEnumerable<SnapshotElement> lines, double similarity = 0.8)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(lines);
        var elements = root.SelfAndDescendants().Where(e => e.Bounds is { IsEmpty: false }).ToList();
        var added = new List<SnapshotElement>();
        foreach (var line in lines)
        {
            if (Normalize(line.Name) is not { } text || line.Bounds is not { IsEmpty: false } box)
            {
                continue;
            }

            var centerX = box.X + (box.Width / 2);
            var centerY = box.Y + (box.Height / 2);

            // Never the content of a password field (invariant 19), whatever the field shows.
            if (elements.Any(e => (e.States & SnapshotStates.Password) != 0 && Overlaps(e.Bounds!.Value, box)) ||
                elements.Any(e => Overlaps(e.Bounds!.Value, box) && Covers(e, text, similarity)))
            {
                continue;
            }

            var host = DeepestContaining(root, centerX, centerY) ?? root;
            host.Children.Add(line);
            added.Add(line);
        }

        return added;
    }

    private static bool Covers(SnapshotElement element, string text, double similarity)
    {
        foreach (var candidate in new[] { element.Name, element.Value, element.LabeledBy })
        {
            if (Normalize(candidate) is not { } value)
            {
                continue;
            }

            if (string.Equals(value, text, StringComparison.OrdinalIgnoreCase) ||
                (Math.Min(value.Length, text.Length) >= 3 &&
                 (value.Contains(text, StringComparison.OrdinalIgnoreCase) || text.Contains(value, StringComparison.OrdinalIgnoreCase))) ||
                FuzzySimilarity.Score(value, text, caseInsensitive: true) >= similarity)
            {
                return true;
            }
        }

        return false;
    }

    private static SnapshotElement? DeepestContaining(SnapshotElement element, int x, int y)
    {
        if (element.Tech == "ocr" || element.Bounds is not { IsEmpty: false } b || x < b.Left || y < b.Top || x >= b.Right || y >= b.Bottom)
        {
            return null;
        }

        foreach (var child in element.Children)
        {
            if (DeepestContaining(child, x, y) is { } deeper)
            {
                return deeper;
            }
        }

        return element;
    }

    private static bool Overlaps(NodeBounds a, NodeBounds b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
}
