using Uix.Core.Drivers;

namespace Uix.Core.Selectors.Model;

/// <param name="Ast">Selector of the included segments; <c>null</c> if nothing is included or the text does not parse.</param>
/// <param name="Text">Canonical text (empty if nothing is included).</param>
/// <param name="Diagnostics">Positions refer to <paramref name="Text"/>.</param>
public sealed record BuildResult(SelectorAst? Ast, string Text, IReadOnlyList<SelectorDiagnostic> Diagnostics);

/// <summary>Model → selector (SPEC §5.6). The text always comes from <see cref="SelectorFormatter"/>.</summary>
public static class SelectorModelBuilder
{
    public const string EmptyModel = "EmptyModel";

    public static BuildResult Build(SelectorModel model, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(drivers);
        var ast = ToAst(model);
        if (ast is null)
        {
            return new BuildResult(null, "", [SelectorDiagnostic.Error(EmptyModel, "No segment is included in the selector.", new TextSpan(0, 0))]);
        }

        // An anchor text that does not parse on its own is an error even if the whole text happens to parse (review S12a:
        // "text, 5" would smuggle in a maxDistance, "text) >> button:near(text" a segment). Positions refer to the built text.
        var formatted = SelectorFormatter.Format(ast, drivers);
        if (AnchorErrors(ast, formatted) is { Count: > 0 } anchorErrors)
        {
            return new BuildResult(null, formatted, anchorErrors);
        }

        // Re-parse the formatted text: diagnostics (unknown key, invalid regex, roles or keys that are not identifiers)
        // then carry positions in the text the client shows.
        var analysis = SelectorEngine.Analyze(formatted, drivers);
        var text = analysis.Canonical ?? SelectorFormatter.Format(ast, drivers);
        return new BuildResult(analysis.Ast, text, analysis.Diagnostics);
    }

    /// <summary>
    /// Selector of the included segments; <paramref name="upTo"/> limits it to segments 0..upTo. The first included
    /// segment matches top-level elements only if it is segment 0, otherwise it is searched with a leading <c>&gt;&gt;</c>.
    /// </summary>
    public static SelectorAst? ToAst(SelectorModel model, int? upTo = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var last = Math.Min(upTo ?? int.MaxValue, model.Segments.Count - 1);
        var steps = new List<Step>();
        var previous = -1;
        string? inheritedTech = null;
        for (var i = 0; i <= last; i++)
        {
            var segment = model.Segments[i];
            if (!segment.Included)
            {
                continue;
            }

            var combinator = previous == i - 1 ? Combinator.Child : Combinator.Descendant;
            var filters = segment.Attributes
                .Where(a => a.Included)
                .Select(a => a.Op == FilterOp.Exists
                    ? new Filter(a.Key, FilterOp.Exists, "", false, default, default, default)
                    : new Filter(a.Key, a.Op, a.Value, a.CaseInsensitive, default, default, default, a.Op == FilterOp.Fuzzy ? a.Threshold : null))
                .ToArray();
            var tech = string.Equals(segment.Tech, inheritedTech, StringComparison.OrdinalIgnoreCase) ? null : segment.Tech;
            var spatial = segment.Anchors?.Where(a => a.Included).Select(ToPseudo).ToArray();
            steps.Add(new Step(combinator, new Segment(tech, segment.Role, filters, segment.Nth, default, default, Spatial: spatial is { Length: > 0 } ? spatial : null)));
            inheritedTech = segment.Tech;
            previous = i;
        }

        return steps.Count == 0 ? null : new SelectorAst(steps);
    }

    /// <summary>The parse errors of raw (unparsable) anchor texts, shifted to their position in <paramref name="text"/>.</summary>
    private static List<SelectorDiagnostic> AnchorErrors(SelectorAst ast, string text)
    {
        var errors = new List<SelectorDiagnostic>();
        var from = 0;
        foreach (var pseudo in ast.Steps.SelectMany(s => s.Segment.Anchors))
        {
            var marker = $":{SpatialRelations.Name(pseudo.Relation)}(";
            var at = text.IndexOf(marker, from, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            from = at + marker.Length;
            if (pseudo.Anchor is null && SelectorParser.ParseAnchor(pseudo.AnchorText ?? "").Error is { } error)
            {
                var span = new TextSpan(from + error.Span.Start, from + error.Span.End);
                errors.Add(error with { Message = $"Anchor of '{marker.TrimEnd('(')}': {error.Message}", Span = span });
            }
        }

        return errors;
    }

    /// <summary>
    /// A model anchor as pseudo-class. An anchor text that does not parse is kept raw: the formatter writes it, and
    /// re-parsing the built text reports the error at its position in the whole selector.
    /// </summary>
    private static SpatialPseudo ToPseudo(ModelAnchor anchor)
    {
        var raw = (anchor.Selector ?? "").Trim();
        var parsed = SelectorParser.ParseAnchor(raw);
        return new SpatialPseudo(anchor.Relation, parsed.Ast, anchor.MaxDistance, default, default, parsed.Ast is null ? raw : null);
    }
}
