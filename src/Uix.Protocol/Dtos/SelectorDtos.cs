namespace Uix.Protocol.Dtos;

public enum DiagnosticSeverity
{
    Error,
    Warning,
}

/// <summary>Syntax or semantic finding about a selector (SPEC §6.3). Positions are UTF-16 offsets, <c>end</c> exclusive.</summary>
public sealed record Diagnostic
{
    public required DiagnosticSeverity Severity { get; init; }

    /// <summary>Stable code, e.g. <c>SyntaxError</c>, <c>UnknownRole</c>, <c>UnknownKey</c>, <c>InvalidRegex</c>.</summary>
    public required string Code { get; init; }

    public required string Message { get; init; }

    public required int Start { get; init; }

    public required int End { get; init; }
}

/// <summary>Number of candidates after one segment of a selector.</summary>
public sealed record SegmentResult
{
    public required int Index { get; init; }

    /// <summary>Canonical text of the segment, without combinator.</summary>
    public required string Text { get; init; }

    public required int Candidates { get; init; }

    /// <summary>Per spatial pseudo-class of the segment: the anchors found (S12a, capability <c>spatial</c>); absent without anchors.</summary>
    public IReadOnlyList<AnchorResult>? Anchors { get; init; }
}

/// <summary>Anchors found for one spatial pseudo-class of a segment, summed over the segment's contexts (SPEC-PHASE2 §4.3).</summary>
public sealed record AnchorResult
{
    /// <summary>Position of the pseudo-class within its segment (0-based, written order).</summary>
    public required int Index { get; init; }

    /// <summary>Canonical text of the relative anchor selector.</summary>
    public required string Text { get; init; }

    public required int Candidates { get; init; }
}

public sealed record SelectorParseParams
{
    public required string Text { get; init; }
}

public sealed record SelectorParseResult
{
    /// <summary>No errors (warnings allowed).</summary>
    public required bool Ok { get; init; }

    /// <summary>Canonical form; absent on a syntax error.</summary>
    public string? Canonical { get; init; }

    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}

public sealed record SelectorValidateParams
{
    public required string Text { get; init; }

    /// <summary>Budget for the whole evaluation (default 5000, 1–60000).</summary>
    public int? TimeoutMs { get; init; }

    /// <summary>Matches returned (default 100, 1–1000); <c>count</c> is always the full number.</summary>
    public int? MaxResults { get; init; }

    /// <summary>Highlight the first 50 matches (default colour and duration).</summary>
    public bool? Highlight { get; init; }
}

public sealed record SelectorValidateResult
{
    public required int Count { get; init; }

    /// <summary><c>count</c> exceeds the number of returned matches.</summary>
    public required bool Truncated { get; init; }

    public required int DurationMs { get; init; }

    public required IReadOnlyList<SegmentResult> Segments { get; init; }

    public required IReadOnlyList<NodeSummary> Matches { get; init; }

    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }

    /// <summary>Set when <c>highlight</c> was requested and at least one match has a rectangle.</summary>
    public string? HighlightId { get; init; }
}

/// <summary><c>error.data</c> of <c>SelectorSyntax</c> (-32001).</summary>
public sealed record SelectorSyntaxErrorData
{
    public required int Start { get; init; }

    public required int End { get; init; }

    /// <summary>What the parser expected at <see cref="Start"/>, e.g. <c>']'</c>.</summary>
    public required IReadOnlyList<string> Expected { get; init; }
}
