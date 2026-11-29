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

        // Re-parse the formatted text: diagnostics (unknown key, invalid regex, roles or keys that are not identifiers)
        // then carry positions in the text the client shows.
        var analysis = SelectorEngine.Analyze(SelectorFormatter.Format(ast, drivers), drivers);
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
                .Select(a => new Filter(a.Key, a.Op, a.Value, a.CaseInsensitive, default, default, default, a.Op == FilterOp.Fuzzy ? a.Threshold : null))
                .ToArray();
            var tech = string.Equals(segment.Tech, inheritedTech, StringComparison.OrdinalIgnoreCase) ? null : segment.Tech;
            steps.Add(new Step(combinator, new Segment(tech, segment.Role, filters, segment.Nth, default, default)));
            inheritedTech = segment.Tech;
            previous = i;
        }

        return steps.Count == 0 ? null : new SelectorAst(steps);
    }
}
