namespace Uix.Protocol.Dtos;

/// <summary>Exactly one of <see cref="ElementId"/> or <see cref="Rect"/> must be set (checked by the server).</summary>
public sealed record HighlightTarget
{
    public string? ElementId { get; init; }

    public Rect? Rect { get; init; }
}

public sealed record HighlightShowParams
{
    /// <summary>1–50 targets.</summary>
    public required IReadOnlyList<HighlightTarget> Targets { get; init; }

    /// <summary><c>#RRGGBB</c>; default blue.</summary>
    public string? Color { get; init; }

    /// <summary>Label for every target; default: <c>role · name</c> for elements, none for rectangles.</summary>
    public string? Label { get; init; }

    /// <summary>Default 3000, 1–60000. A newer <c>highlight.show</c> replaces this highlight earlier.</summary>
    public int? DurationMs { get; init; }
}

public sealed record HighlightShowResult
{
    public required string HighlightId { get; init; }
}

public sealed record HighlightClearParams
{
    /// <summary>Clears only this highlight (if it is still shown); absent = clear whatever is shown.</summary>
    public string? HighlightId { get; init; }
}
