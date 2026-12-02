using System.Globalization;
using System.Text;
using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <summary>
/// The only place where selector text is produced (SPEC §5.5, ARCHITECTURE §4.3). Canonical form: roles and keys in the
/// driver's canonical spelling, keys in the driver's order (then alphabetical, stable for duplicates), redundant
/// <c>tech::</c> prefixes omitted, <c>", "</c> between filters, <c>" &gt; "</c>/<c>" &gt;&gt; "</c> between segments.
/// Without a registry the text is only normalised syntactically (spacing, escapes).
/// </summary>
public static class SelectorFormatter
{
    public static string Format(SelectorAst ast, DriverRegistry? drivers = null)
    {
        ArgumentNullException.ThrowIfNull(ast);
        var segments = FormatSegments(ast, drivers);
        var text = new StringBuilder();
        for (var i = 0; i < ast.Steps.Count; i++)
        {
            if (i > 0)
            {
                text.Append(ast.Steps[i].Combinator == Combinator.Child ? " > " : " >> ");
            }
            else if (ast.LeadingDescendant)
            {
                text.Append(">> ");
            }

            text.Append(segments[i]);
        }

        return text.ToString();
    }

    /// <summary>Canonical text of every segment (without combinators), e.g. for per-segment match counts.</summary>
    public static IReadOnlyList<string> FormatSegments(SelectorAst ast, DriverRegistry? drivers = null) =>
        FormatSegments(ast, drivers, drivers?.DefaultTech);

    /// <summary>
    /// Canonical text of a relative anchor selector (SPEC-PHASE2 §4.1): without a leading <c>&gt;&gt;</c>, with a leading
    /// <c>&gt; </c> only for a child anchor; <paramref name="inheritedTech"/> is the tech of the segment that carries it.
    /// </summary>
    public static string FormatAnchor(SelectorAst anchor, DriverRegistry? drivers = null, string? inheritedTech = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var segments = FormatSegments(anchor, drivers, inheritedTech ?? drivers?.DefaultTech);
        var text = new StringBuilder();
        for (var i = 0; i < anchor.Steps.Count; i++)
        {
            if (i > 0)
            {
                text.Append(anchor.Steps[i].Combinator == Combinator.Child ? " > " : " >> ");
            }
            else if (anchor.Steps[0].Combinator == Combinator.Child)
            {
                text.Append("> ");
            }

            text.Append(segments[i]);
        }

        return text.ToString();
    }

    private static string[] FormatSegments(SelectorAst ast, DriverRegistry? drivers, string? inherited)
    {
        ArgumentNullException.ThrowIfNull(ast);
        var result = new string[ast.Steps.Count];
        for (var i = 0; i < ast.Steps.Count; i++)
        {
            var segment = ast.Steps[i].Segment;
            var tech = segment.Tech is null ? inherited : CanonicalTech(segment.Tech, drivers);
            var showTech = segment.Tech is not null && (inherited is null || !string.Equals(tech, inherited, StringComparison.OrdinalIgnoreCase));
            var vocabulary = tech is not null && drivers is not null && drivers.TryGet(tech, out var driver) ? driver.Vocabulary : null;
            result[i] = FormatSegment(segment, showTech ? tech : null, vocabulary, drivers, tech);
            inherited = tech;
        }

        return result;
    }

    private static string CanonicalTech(string tech, DriverRegistry? drivers) => drivers is null ? tech : tech.ToLowerInvariant();

    private static string FormatSegment(Segment segment, string? techPrefix, DriverVocabulary? vocabulary, DriverRegistry? drivers, string? tech)
    {
        var text = new StringBuilder();
        if (techPrefix is not null)
        {
            text.Append(techPrefix).Append("::");
        }

        text.Append(vocabulary?.CanonicalRole(segment.Role) ?? segment.Role);

        if (segment.Filters.Count > 0)
        {
            IEnumerable<(string Key, Filter Filter)> filters = segment.Filters.Select(f => (vocabulary?.CanonicalKey(f.Key) ?? f.Key, f));
            if (vocabulary is not null)
            {
                // OrderBy is stable: duplicate keys keep their written order.
                filters = filters.OrderBy(f => vocabulary.KeyOrder(f.Key)).ThenBy(f => f.Key, StringComparer.Ordinal);
            }

            text.Append('[');
            var first = true;
            foreach (var (key, filter) in filters)
            {
                if (!first)
                {
                    text.Append(", ");
                }

                first = false;
                if (filter.Op == FilterOp.Exists)
                {
                    text.Append(key); // presence filter: no operator, value or flags (SPEC-PHASE3 §4.4)
                    continue;
                }

                text.Append(key).Append(OperatorText(filter.Op));
                AppendString(text, filter.Value);
                if (filter.Op == FilterOp.Fuzzy && filter.Threshold is { } threshold && threshold != FuzzySimilarity.DefaultThreshold)
                {
                    // Shortest round-trip form, invariant: 0.75, 1 (SPEC-PHASE2 §4.1). Invalid values (from a model) are
                    // written as they are; re-parsing reports them.
                    text.Append(' ').Append(threshold.ToString(CultureInfo.InvariantCulture));
                }

                if (filter.CaseInsensitive)
                {
                    text.Append(" i");
                }
            }

            text.Append(']');
        }

        foreach (var pseudo in segment.Anchors)
        {
            text.Append(':').Append(SpatialRelations.Name(pseudo.Relation)).Append('(');
            text.Append(pseudo.Anchor is { } anchor ? FormatAnchor(anchor, drivers, tech) : pseudo.AnchorText?.Trim());
            if (pseudo.MaxDistance is { } maxDistance)
            {
                text.Append(", ").Append(maxDistance.ToString(CultureInfo.InvariantCulture));
            }

            text.Append(')');
        }

        if (segment.Nth is { } nth)
        {
            text.Append(":nth(").Append(nth.ToString(CultureInfo.InvariantCulture)).Append(')');
        }

        return text.ToString();
    }

    public static string OperatorText(FilterOp op) => op switch
    {
        FilterOp.Equals => "=",
        FilterOp.NotEquals => "!=",
        FilterOp.Regex => "=~",
        FilterOp.Contains => "*=",
        FilterOp.StartsWith => "^=",
        FilterOp.EndsWith => "$=",
        FilterOp.Fuzzy => "~=",
        FilterOp.Exists => "",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };

    /// <summary>
    /// Escapes minimally: <c>"</c> always, a backslash only where the parser would otherwise read an escape (before
    /// <c>"</c> or <c>\</c>, or at the end). So <c>^\d+$</c> stays readable.
    /// </summary>
    private static void AppendString(StringBuilder text, string value)
    {
        text.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"' || (c == '\\' && (i + 1 == value.Length || value[i + 1] is '"' or '\\')))
            {
                text.Append('\\');
            }

            text.Append(c);
        }

        text.Append('"');
    }
}
