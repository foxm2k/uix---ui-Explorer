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

public sealed record SelectorBuildResult
{
    /// <summary>Canonical text; empty if no segment is included.</summary>
    public required string Text { get; init; }

    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}
