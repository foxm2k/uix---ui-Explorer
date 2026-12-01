using Uix.Core.Drivers;

namespace Uix.Core.Selectors;

/// <summary>
/// Geometry of the spatial anchor pseudo-classes (SPEC-PHASE2 §4.3). Rectangles are half-open physical pixels; the
/// directional relations accept a tolerance of <see cref="Tolerance"/> px (touching or slightly overlapping labels).
/// </summary>
public static class SpatialGeometry
{
    public const int Tolerance = 2;

    /// <summary>A usable rectangle for spatial comparisons: present, with an area, not offscreen.</summary>
    public static bool HasUsableBounds(INode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Bounds is { IsEmpty: false } && !node.IsOffscreen;
    }

    /// <summary>
    /// Distance of candidate <paramref name="c"/> to anchor <paramref name="a"/> if <paramref name="relation"/> holds
    /// (ignoring <c>maxDistance</c>), otherwise <c>null</c>. Containment (either way) never relates.
    /// </summary>
    public static double? Distance(SpatialRelation relation, NodeBounds c, NodeBounds a)
    {
        if (c.Contains(a) || a.Contains(c))
        {
            return null;
        }

        var vertical = c.Top < a.Bottom && a.Top < c.Bottom;
        var horizontal = c.Left < a.Right && a.Left < c.Right;
        return relation switch
        {
            SpatialRelation.RightOf => c.Left >= a.Right - Tolerance && vertical ? Math.Max(0, c.Left - a.Right) : null,
            SpatialRelation.LeftOf => c.Right <= a.Left + Tolerance && vertical ? Math.Max(0, a.Left - c.Right) : null,
            SpatialRelation.Below => c.Top >= a.Bottom - Tolerance && horizontal ? Math.Max(0, c.Top - a.Bottom) : null,
            SpatialRelation.Above => c.Bottom <= a.Top + Tolerance && horizontal ? Math.Max(0, a.Top - c.Bottom) : null,
            SpatialRelation.Near => Gap(c, a),
            _ => null,
        };
    }

    /// <summary>Euclidean length of the gap between two rectangles (0 if they overlap or touch).</summary>
    public static double Gap(NodeBounds c, NodeBounds a)
    {
        double dx = Math.Max(0, Math.Max(a.Left - c.Right, c.Left - a.Right));
        double dy = Math.Max(0, Math.Max(a.Top - c.Bottom, c.Top - a.Bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// The pseudo-class holds for <paramref name="candidate"/> with at least one of <paramref name="anchors"/>; returns the
    /// smallest qualifying distance, or <c>null</c>. Identity and elements without usable bounds never relate.
    /// </summary>
    public static double? BestDistance(INode candidate, IEnumerable<INode> anchors, SpatialRelation relation, int? maxDistance)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(anchors);
        if (!HasUsableBounds(candidate))
        {
            return null;
        }

        double? limit = maxDistance ?? (relation == SpatialRelation.Near ? SpatialPseudo.DefaultNearDistance : null);
        double? best = null;
        foreach (var anchor in anchors)
        {
            if (anchor.Identity == candidate.Identity || !HasUsableBounds(anchor))
            {
                continue;
            }

            if (Distance(relation, candidate.Bounds!.Value, anchor.Bounds!.Value) is { } distance &&
                (limit is null || distance <= limit) && (best is null || distance < best))
            {
                best = distance;
            }
        }

        return best;
    }
}
