namespace Uix.Protocol.Dtos;

/// <summary>
/// <c>page.snapshot</c> (SPEC-PHASE5 §5, capability <c>snapshot</c>): a compact text view of an element's subtree for language models.
/// Exactly one of <see cref="ElementId"/> or <see cref="Selector"/> (checked by the server).
/// </summary>
public sealed record PageSnapshotParams
{
    /// <summary>Root of the snapshot (e.g. a window).</summary>
    public string? ElementId { get; init; }

    /// <summary>Selector that must match exactly one element (the root); otherwise <c>InvalidParams</c> with the number of matches.</summary>
    public string? Selector { get; init; }

    /// <summary>Most nodes in the result (default 300, 1–2000).</summary>
    public int? MaxNodes { get; init; }

    /// <summary>Longest text in characters (default 12000, 1000–100000).</summary>
    public int? MaxChars { get; init; }

    /// <summary>Also nodes that are not visible (scrolled away, hidden); default false.</summary>
    public bool? IncludeOffscreen { get; init; }

    /// <summary>Also text recognized by OCR that no node names (as <c>ocr:line</c>); default false. Needs a ready <c>ocr</c> driver.</summary>
    public bool? IncludeOcr { get; init; }
}

public sealed record PageSnapshotResult
{
    /// <summary>One line per node: indentation, role (tech prefix if not uia), quoted name, elementId, attributes and states.</summary>
    public required string Text { get; init; }

    /// <summary>The nodes of <see cref="Text"/> in the same order (depth-first).</summary>
    public required IReadOnlyList<SnapshotNode> Nodes { get; init; }

    /// <summary>Nodes after compaction (shown or not).</summary>
    public required int Total { get; init; }

    /// <summary>A budget (<c>maxNodes</c>/<c>maxChars</c>) cut the result; the text ends with a hint how to continue.</summary>
    public required bool Truncated { get; init; }

    public required int DurationMs { get; init; }

    /// <summary>Warnings, e.g. <c>PartialResult</c> (a part did not answer) or <c>TechUnavailable</c> (OCR not ready).</summary>
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
}

/// <summary>One node of a snapshot. Only interactive nodes (and the root) carry an <see cref="ElementId"/>.</summary>
public sealed record SnapshotNode
{
    /// <summary>Usable with every element method and <c>action.*</c>; absent for non-interactive nodes.</summary>
    public string? ElementId { get; init; }

    /// <summary>Nesting level below the root (root = 0).</summary>
    public required int Depth { get; init; }

    public required string Tech { get; init; }

    public required string Role { get; init; }

    /// <summary>Shortened to 80 characters.</summary>
    public string? Name { get; init; }

    /// <summary>Current value of an editable field that is not sensitive (never of password fields); shortened to 80 characters.</summary>
    public string? Value { get; init; }

    /// <summary>
    /// <c>disabled</c>, <c>checked</c>, <c>selected</c>, <c>expanded</c>, <c>collapsed</c>, <c>focused</c>, <c>offscreen</c>,
    /// <c>readonly</c>, <c>password</c>; absent if none.
    /// </summary>
    public IReadOnlyList<string>? States { get; init; }

    public Rect? Rect { get; init; }
}

/// <summary>
/// <c>page.annotatedScreenshot</c> (SPEC-PHASE5 §5.4): a screenshot like <c>element.screenshot</c> with numbered frames on the
/// interactive, visible elements (Set-of-Mark). Exactly one of <see cref="ElementId"/> or <see cref="Selector"/>.
/// </summary>
public sealed record AnnotatedScreenshotParams
{
    public string? ElementId { get; init; }

    /// <summary>Selector that must match exactly one element.</summary>
    public string? Selector { get; init; }

    /// <summary>Pixels added on every side before clipping; default 0, 0–500.</summary>
    public int? Padding { get; init; }

    /// <summary>Longest edge of the image (16–8192, default: no scaling); marks are drawn after scaling.</summary>
    public int? MaxDimension { get; init; }

    /// <summary>Most marks (default 50, 1–200); larger elements and those further up come first.</summary>
    public int? MaxMarks { get; init; }

    /// <summary>Also mark text lines found by OCR that no element names (<c>ocr:line</c>).</summary>
    public bool? IncludeOcr { get; init; }
}

public sealed record AnnotatedScreenshotResult
{
    /// <summary>Always <c>image/png</c>.</summary>
    public required string MimeType { get; init; }

    /// <summary>The annotated image, base64-encoded.</summary>
    public required string Data { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>The captured screen area in physical pixels.</summary>
    public required Rect Rect { get; init; }

    /// <summary>Image width / captured width (1 = not scaled).</summary>
    public required double Scale { get; init; }

    /// <summary>Another window covers part of the root element.</summary>
    public bool? Occluded { get; init; }

    /// <summary>Legend: one entry per frame in the image.</summary>
    public required IReadOnlyList<ScreenshotMark> Marks { get; init; }

    /// <summary>More elements qualified than <c>maxMarks</c>.</summary>
    public required bool Truncated { get; init; }
}

/// <summary>One numbered frame of an annotated screenshot.</summary>
public sealed record ScreenshotMark
{
    /// <summary>The number in the image: the number of <see cref="ElementId"/> (<c>42</c> for <c>e:42</c>).</summary>
    public required int Label { get; init; }

    public required string ElementId { get; init; }

    public required string Tech { get; init; }

    public required string Role { get; init; }

    /// <summary>Shortened to 80 characters.</summary>
    public string? Name { get; init; }

    /// <summary>The element's rectangle in physical screen pixels.</summary>
    public required Rect Rect { get; init; }

    /// <summary>The frame in image pixels (after scaling, clipped to the image).</summary>
    public required Rect ImageRect { get; init; }
}
