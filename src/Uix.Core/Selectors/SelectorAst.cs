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
}

/// <summary>One <c>key op "value" [threshold] [i]</c> filter. <see cref="Key"/> is an open string (driver vocabulary).</summary>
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
/// One segment <c>[tech::](role|*)[filters][:nth(n)]</c>. <see cref="Tech"/> and <see cref="Role"/> are open strings;
/// <see cref="Tech"/> <c>null</c> means "inherit from the previous segment" (the first segment inherits the default tech).
/// </summary>
public sealed record Segment(
    string? Tech,
    string Role,
    IReadOnlyList<Filter> Filters,
    int? Nth,
    TextSpan Span,
    TextSpan RoleSpan,
    TextSpan? TechSpan = null)
{
    public const string AnyRole = "*";

    public bool IsAnyRole => Role == AnyRole;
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
