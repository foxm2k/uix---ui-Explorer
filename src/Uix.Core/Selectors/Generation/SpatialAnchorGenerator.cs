using Uix.Core.Drivers;
using Uix.Core.Selectors.Model;

namespace Uix.Core.Selectors.Generation;

/// <summary>Target or anchor cannot take part in a spatial relation (no rectangle, offscreen, containment) → <c>InvalidParams</c>.</summary>
public sealed class SpatialAnchorException(string message) : Exception(message);

/// <param name="Anchor">Relation, relative anchor text, <c>maxDistance</c> (only for a far <c>near</c>), the anchor element.</param>
/// <param name="Unique">The anchor selector matches exactly the anchor in the context (without <c>:nth</c>).</param>
public sealed record AnchorGenerationResult(ModelAnchor Anchor, bool Unique, IReadOnlyList<SelectorDiagnostic> Diagnostics);

/// <summary>
/// <c>selector.anchor</c> (SPEC-PHASE2 §6): the relation of a target to an anchor element and a relative selector for the
/// anchor inside a context, by the generator's rules (attribute sets of the profile's target keys, unique if possible,
/// otherwise the most selective set plus <c>:nth</c>).
/// </summary>
public static class SpatialAnchorGenerator
{
    /// <param name="context">Where the anchor selector is evaluated; <c>null</c> = the target's top-level element.</param>
    /// <exception cref="SpatialAnchorException">No usable rectangles, identical elements, containment, anchor outside the context.</exception>
    public static async Task<AnchorGenerationResult> GenerateAsync(
        INode target, INode anchor, INode? context, DriverRegistry drivers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(drivers);
        if (!drivers.TryGet(target.Tech, out var driver))
        {
            throw new NotSupportedException($"No driver for tech '{target.Tech}'.");
        }

        if (!SpatialGeometry.HasUsableBounds(target))
        {
            throw new SpatialAnchorException("The element has no rectangle or is offscreen; it cannot be located relative to an anchor.");
        }

        if (!SpatialGeometry.HasUsableBounds(anchor))
        {
            throw new SpatialAnchorException("The anchor has no rectangle or is offscreen.");
        }

        if (anchor.Identity == target.Identity)
        {
            throw new SpatialAnchorException("The anchor is the element itself.");
        }

        if (!CrossTech.SameTech(anchor.Tech, target.Tech))
        {
            throw new SpatialAnchorException(
                $"The anchor ({anchor.Tech}) and the element ({target.Tech}) belong to different technologies; a spatial anchor stays in the element's technology.");
        }

        var (relation, maxDistance) = RelationOf(target.Bounds!.Value, anchor.Bounds!.Value);

        // Chains across technologies (SPEC-PHASE3 §5.1): the default context is the top-level window, also for foreign elements.
        if (context is null)
        {
            var (targetRoot, targetChain) = await CrossTech.GetChainAsync(target, drivers, cancellationToken).ConfigureAwait(false);
            context = targetChain.Count >= 1 ? targetChain[0] : targetRoot;
        }

        var (anchorRoot, anchorChain) = await CrossTech.GetChainAsync(anchor, drivers, cancellationToken).ConfigureAwait(false);
        if (anchorRoot.Identity != context.Identity && !anchorChain.Take(anchorChain.Count - 1).Any(n => n.Identity == context.Identity))
        {
            throw new SpatialAnchorException("The anchor is not inside the context; pick an anchor in the same window (or a wider context).");
        }

        var profile = driver.Generation;
        var role = driver.Vocabulary.CanonicalRole(anchor.Role);
        var stable = profile.TargetKeys.Where(k => profile.IsStable(k, anchor.GetAttribute(k))).ToArray();
        var found = (await CrossTech.FindAsync(driver, context, new Segment(null, role, [], null, default, default), Combinator.Descendant, stable, cancellationToken)
            .ConfigureAwait(false)).Result;
        var candidates = found.Candidates.Where(c => driver.Vocabulary.Comparer.Equals(c.Role, role)).ToArray();

        var sets = stable.Select(k => new[] { k }).ToList();
        sets.Add([]);
        for (var i = 0; i < stable.Length; i++)
        {
            for (var j = i + 1; j < stable.Length; j++)
            {
                sets.Add([stable[i], stable[j]]);
            }
        }

        (string[] Keys, int Count, int Position)? best = null;
        foreach (var keys in sets)
        {
            var matches = candidates.Where(c => keys.All(k => c.GetAttribute(k) == anchor.GetAttribute(k))).ToList();
            var position = matches.FindIndex(c => c.Identity == anchor.Identity) + 1;
            if (position == 0)
            {
                continue;
            }

            if (matches.Count == 1)
            {
                return Result(keys, null, unique: true);
            }

            if (best is null || matches.Count < best.Value.Count)
            {
                best = (keys, matches.Count, position);
            }
        }

        // The anchor is not among the candidates (e.g. not a control element): role only, it will be reported by Validate.
        return best is { } b ? Result(b.Keys, b.Position, unique: false) : Result([], null, unique: false);

        AnchorGenerationResult Result(string[] keys, int? nth, bool unique)
        {
            var filters = keys.Select(k => new Filter(k, FilterOp.Equals, anchor.GetAttribute(k) ?? "", false, default, default, default)).ToArray();
            var ast = new SelectorAst([new Step(Combinator.Descendant, new Segment(null, role, filters, nth, default, default))]);
            var text = SelectorFormatter.FormatAnchor(ast, drivers, driver.Tech);
            IReadOnlyList<SelectorDiagnostic> diagnostics = unique
                ? []
                : [SelectorDiagnostic.Warning(DiagnosticCodes.AmbiguousAnchor,
                    "No attribute set makes the anchor unique in the context" + (nth is null ? "." : "; its position (:nth) was added."),
                    new TextSpan(0, text.Length))];
            return new AnchorGenerationResult(new ModelAnchor(relation, text, maxDistance, Included: true, anchor), unique, diagnostics);
        }
    }

    /// <summary>
    /// The first relation in the generator's order that holds; otherwise <c>near</c> with <c>maxDistance</c> = the gap rounded
    /// up when it exceeds the default of 100 px.
    /// </summary>
    public static (SpatialRelation Relation, int? MaxDistance) RelationOf(NodeBounds target, NodeBounds anchor)
    {
        foreach (var relation in SpatialRelations.GeneratorOrder)
        {
            if (SpatialGeometry.Distance(relation, target, anchor) is { } distance &&
                (relation != SpatialRelation.Near || distance <= SpatialPseudo.DefaultNearDistance))
            {
                return (relation, null);
            }
        }

        if (target.Contains(anchor) || anchor.Contains(target))
        {
            throw new SpatialAnchorException("One element contains the other; containers are never spatial anchors.");
        }

        return (SpatialRelation.Near, (int)Math.Ceiling(SpatialGeometry.Gap(target, anchor)));
    }
}
