namespace Uix.Core.Selectors;

/// <summary>Half-open range <c>[Start, End)</c> of UTF-16 code units in the selector text.</summary>
public readonly record struct TextSpan(int Start, int End)
{
    public int Length => End - Start;

    public override string ToString() => $"{Start}..{End}";
}

/// <summary>How a segment relates to the matches of the previous segment (SPEC §5.1).</summary>
public enum Combinator
{
    /// <summary><c>&gt;</c>: direct child.</summary>
    Child,

    /// <summary><c>&gt;&gt;</c>: any descendant.</summary>
    Descendant,
}

/// <summary>Filter operators of the selector language (part of the language, hence an enum).</summary>
public enum FilterOp
{
    /// <summary><c>=</c></summary>
    Equals,

    /// <summary><c>!=</c></summary>
    NotEquals,

    /// <summary><c>=~</c> (.NET regular expression)</summary>
    Regex,

    /// <summary><c>*=</c></summary>
    Contains,

    /// <summary><c>^=</c></summary>
    StartsWith,

    /// <summary><c>$=</c></summary>
    EndsWith,

    /// <summary><c>~=</c>: similarity score at least the threshold (SPEC-PHASE2 §4.2, <see cref="FuzzySimilarity"/>).</summary>
    Fuzzy,

    /// <summary>
    /// <c>[key]</c> without operator: the element has the attribute, even with an empty value (SPEC-PHASE3 §4.4). Absent means
    /// <see cref="Drivers.INode.GetAttribute"/> returns <c>null</c>; the value of the filter is always empty.
    /// </summary>
    Exists,
}

/// <summary>
/// One <c>key op "value" [threshold] [i]</c> filter, or a presence filter <c>[key]</c> (<see cref="FilterOp.Exists"/>, empty value).
/// <see cref="Key"/> is an open string (driver vocabulary), possibly with a namespace (<c>attr.data-testid</c>).
/// </summary>
/// <param name="Threshold">Only for <see cref="FilterOp.Fuzzy"/>: the written threshold, <c>null</c> = default 0.8.</param>
/// <param name="OpSpan">Position of the operator (e.g. for the <see cref="DiagnosticCodes.FuzzyLooksLikeRegex"/> warning).</param>
public sealed record Filter(
    string Key,
    FilterOp Op,
    string Value,
    bool CaseInsensitive,
    TextSpan Span,
    TextSpan KeySpan,
    TextSpan ValueSpan,
    double? Threshold = null,
    TextSpan OpSpan = default)
{
    /// <summary>Threshold of a <see cref="FilterOp.Fuzzy"/> filter, the default if none was written.</summary>
    public double EffectiveThreshold => Threshold ?? FuzzySimilarity.DefaultThreshold;
}

/// <summary>
/// One segment <c>[tech::](role|*)[filters][:relation(…)]*[:nth(n)]</c>. <see cref="Tech"/> and <see cref="Role"/> are open
/// strings; <see cref="Tech"/> <c>null</c> means "inherit from the previous segment" (the first segment inherits the default tech).
/// </summary>
/// <param name="Spatial">Spatial anchor pseudo-classes (SPEC-PHASE2 §4.3), AND-combined in written order; <c>null</c> = none.</param>
public sealed record Segment(
    string? Tech,
    string Role,
    IReadOnlyList<Filter> Filters,
    int? Nth,
    TextSpan Span,
    TextSpan RoleSpan,
    TextSpan? TechSpan = null,
    IReadOnlyList<SpatialPseudo>? Spatial = null)
{
    public const string AnyRole = "*";

    public bool IsAnyRole => Role == AnyRole;

    /// <summary>The spatial pseudo-classes, empty if there are none.</summary>
    public IReadOnlyList<SpatialPseudo> Anchors => Spatial ?? [];
}

/// <summary>Relation of a spatial anchor pseudo-class (part of the language, a closed set; SPEC-PHASE2 §4.1).</summary>
public enum SpatialRelation
{
    /// <summary><c>:right-of(…)</c>: the candidate lies right of the anchor (label on the left).</summary>
    RightOf,

    /// <summary><c>:left-of(…)</c></summary>
    LeftOf,

    /// <summary><c>:above(…)</c></summary>
    Above,

    /// <summary><c>:below(…)</c>: the candidate lies below the anchor (label above).</summary>
    Below,

    /// <summary><c>:near(…)</c>: gap between the rectangles at most <c>maxDistance</c> (default 100 px).</summary>
    Near,
}

/// <summary>Names of <see cref="SpatialRelation"/> in the selector text.</summary>
public static class SpatialRelations
{
    /// <summary>All relations in the generator's order (SPEC-PHASE2 §5.1): label left, label above, then the rest.</summary>
    public static IReadOnlyList<SpatialRelation> GeneratorOrder { get; } =
        [SpatialRelation.RightOf, SpatialRelation.Below, SpatialRelation.LeftOf, SpatialRelation.Above, SpatialRelation.Near];

    public static string Name(SpatialRelation relation) => relation switch
    {
        SpatialRelation.RightOf => "right-of",
        SpatialRelation.LeftOf => "left-of",
        SpatialRelation.Above => "above",
        SpatialRelation.Below => "below",
        SpatialRelation.Near => "near",
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, null),
    };

    public static bool TryParse(string name, out SpatialRelation relation)
    {
        foreach (var candidate in Enum.GetValues<SpatialRelation>())
        {
            if (string.Equals(Name(candidate), name, StringComparison.Ordinal))
            {
                relation = candidate;
                return true;
            }
        }

        relation = default;
        return false;
    }
}

/// <summary>
/// <c>:relation(anchor[, maxDistance])</c>. <see cref="Anchor"/> is a relative selector evaluated per context of the segment:
/// its first step's combinator is <see cref="Combinator.Child"/> for a leading <c>&gt;</c>, otherwise
/// <see cref="Combinator.Descendant"/>. Anchors never contain spatial pseudo-classes themselves.
/// </summary>
/// <param name="Anchor"><c>null</c> only for pseudo-classes built from a model whose anchor text does not parse (<see cref="AnchorText"/>).</param>
/// <param name="MaxDistance">Physical pixels (≥ 1); <c>null</c> = not written (near: 100 px, directions: unlimited).</param>
/// <param name="AnchorSpan">Position of the anchor selector text (diagnostics such as <c>AmbiguousAnchor</c>).</param>
/// <param name="AnchorText">Raw anchor text, written by the formatter when <see cref="Anchor"/> is <c>null</c>.</param>
public sealed record SpatialPseudo(
    SpatialRelation Relation,
    SelectorAst? Anchor,
    int? MaxDistance,
    TextSpan Span,
    TextSpan AnchorSpan,
    string? AnchorText = null)
{
    /// <summary>Default maximum gap of <c>:near</c> in physical pixels (fixed, independent of the DPI).</summary>
    public const int DefaultNearDistance = 100;
}

/// <summary>A segment plus the combinator that links it to the previous one (for the first step: to the root).</summary>
public sealed record Step(Combinator Combinator, Segment Segment);

/// <summary>
/// Parsed selector. The first step's combinator is <see cref="Combinator.Child"/> (matches top-level windows) unless the
/// selector starts with <c>&gt;&gt;</c> (SPEC §5.1).
/// </summary>
public sealed record SelectorAst(IReadOnlyList<Step> Steps)
{
    public bool LeadingDescendant => Steps.Count > 0 && Steps[0].Combinator == Combinator.Descendant;
}
