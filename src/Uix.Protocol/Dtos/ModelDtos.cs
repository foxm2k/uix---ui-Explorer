namespace Uix.Protocol.Dtos;

/// <summary>Filter operator of the selector language (SPEC §6.3).</summary>
public enum FilterOp
{
    /// <summary><c>=</c></summary>
    Eq,

    /// <summary><c>!=</c></summary>
    Ne,

    /// <summary><c>=~</c></summary>
    Regex,

    /// <summary><c>*=</c></summary>
    Contains,

    /// <summary><c>^=</c></summary>
    Prefix,

    /// <summary><c>$=</c></summary>
    Suffix,

    /// <summary><c>~=</c>: similarity at least <see cref="ModelAttribute.Threshold"/> (capability <c>fuzzy</c>, SPEC-PHASE2 §4.2).</summary>
    Fuzzy,

    /// <summary>
    /// <c>[key]</c>: the element has the attribute, even with an empty value; <see cref="ModelAttribute.Value"/> is empty
    /// (capability <c>multitech</c>, SPEC-PHASE3 §4.4).
    /// </summary>
    Exists,
}

/// <summary>One candidate attribute of a segment; listed whether used or not, so a panel can switch it on and off.</summary>
public sealed record ModelAttribute
{
    public required string Key { get; init; }

    public required FilterOp Op { get; init; }

    public required string Value { get; init; }

    public required bool Included { get; init; }

    public required bool CaseInsensitive { get; init; }

    /// <summary>Hint: the element's value looks generated (GUID, number, hash) and is avoided by the generator.</summary>
    public bool? Volatile { get; init; }

    /// <summary>
    /// Only for <c>op: "fuzzy"</c>: minimum similarity, <c>0 &lt; threshold ≤ 1</c> with at most 3 decimal places; absent = 0.8.
    /// Ignored for other operators.
    /// </summary>
    public double? Threshold { get; init; }
}

/// <summary>Relation of a spatial anchor (SPEC-PHASE2 §4.1): <c>:right-of</c>, <c>:left-of</c>, <c>:above</c>, <c>:below</c>, <c>:near</c>.</summary>
public enum SpatialRelation
{
    RightOf,
    LeftOf,
    Above,
    Below,
    Near,
}

/// <summary>
/// A spatial anchor of a segment (S12a, capability <c>spatial</c>). <c>selector</c> is the canonical text of the relative anchor
/// selector (a string, not a nested model: recursive types cannot be inlined into an MCP input schema).
/// </summary>
public sealed record ModelAnchor
{
    public required SpatialRelation Relation { get; init; }

    /// <summary>Relative selector of the anchor, e.g. <c>text[name="Vorname:"]</c> or <c>&gt; text[aid="Hint"]</c>.</summary>
    public required string Selector { get; init; }

    /// <summary>Physical pixels (≥ 1); absent = not written (near: 100 px, directions: unlimited).</summary>
    public int? MaxDistance { get; init; }

    public required bool Included { get; init; }

    /// <summary>The anchor element if known (generator, <c>selector.anchor</c>); never set by a relink.</summary>
    public string? ElementId { get; init; }
}

/// <summary>One element of the chain (top-level → target).</summary>
public sealed record ModelSegment
{
    /// <summary>The ancestor this segment stands for.</summary>
    public required string ElementId { get; init; }

    public required bool Included { get; init; }

    public required string Tech { get; init; }

    public required string Role { get; init; }

    /// <summary>Applied as <c>:nth(n)</c> when the segment is included (1-based).</summary>
    public int? Nth { get; init; }

    public required IReadOnlyList<ModelAttribute> Attributes { get; init; }

    /// <summary>Spatial anchors (S12a); absent = none. The included ones apply when the segment is included.</summary>
    public IReadOnlyList<ModelAnchor>? Anchors { get; init; }
}

/// <summary>Full Control-View chain of an element with the current selection (SPEC §5.6).</summary>
public sealed record SelectorModel
{
    public required IReadOnlyList<ModelSegment> Segments { get; init; }
}

public sealed record SelectorGenerateParams
{
    public required string ElementId { get; init; }
}

public sealed record SelectorGenerateResult
{
    public required string Text { get; init; }

    /// <summary>Validated: the selector matches exactly this element.</summary>
    public required bool Unique { get; init; }

    /// <summary>Up to three further unique selectors.</summary>
    public required IReadOnlyList<string> Alternatives { get; init; }

    public required SelectorModel Model { get; init; }
}

public sealed record SelectorModelParams
{
    public required string ElementId { get; init; }

    /// <summary>Selector text to map onto the element's chain ("re-link"); absent = the generated selection.</summary>
    public string? Text { get; init; }
}

public sealed record SelectorModelResult
{
    public required SelectorModel Model { get; init; }

    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}

public sealed record SelectorBuildParams
{
    public required SelectorModel Model { get; init; }
}

/// <summary><c>selector.anchor</c> (S12a): relation and relative selector of an anchor element for a segment element.</summary>
public sealed record SelectorAnchorParams
{
    /// <summary>The element the anchor is for (a segment of the model).</summary>
    public required string ElementId { get; init; }

    public required string AnchorElementId { get; init; }

    /// <summary>Where the anchor selector is evaluated; absent = the top-level window of <c>elementId</c>.</summary>
    public string? ContextElementId { get; init; }
}

public sealed record SelectorAnchorResult
{
    public required ModelAnchor Anchor { get; init; }

    /// <summary>The anchor selector matches exactly the anchor in the context (without <c>:nth</c>).</summary>
    public required bool Unique { get; init; }

    /// <summary>Positions refer to <c>anchor.selector</c>.</summary>
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}

public sealed record SelectorBuildResult
{
    /// <summary>Canonical text; empty if no segment is included.</summary>
    public required string Text { get; init; }

    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}
