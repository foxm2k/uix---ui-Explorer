namespace Uix.Protocol;

/// <summary>Server-side limits that clients can rely on (SPEC §6.4).</summary>
public static class ProtocolLimits
{
    /// <summary>Default <c>limit</c> of <c>tree.children</c>.</summary>
    public const int DefaultChildrenLimit = 1000;

    /// <summary>Largest accepted <c>limit</c> of <c>tree.children</c>.</summary>
    public const int MaxChildrenLimit = 5000;

    /// <summary>Longest accepted selector text (UTF-16 code units).</summary>
    public const int MaxSelectorLength = 8192;

    /// <summary>Default and range of <c>selector.validate</c> <c>timeoutMs</c>.</summary>
    public const int DefaultValidateTimeoutMs = 5000;
    public const int MaxValidateTimeoutMs = 60000;

    /// <summary>Default and maximum of <c>selector.validate</c> <c>maxResults</c>.</summary>
    public const int DefaultValidateMaxResults = 100;
    public const int MaxValidateMaxResults = 1000;

    /// <summary>Budget of <c>selector.generate</c>/<c>selector.model</c>; the picker uses <see cref="PickerGenerateTimeoutMs"/>.</summary>
    public const int GenerateTimeoutMs = 5000;
    public const int PickerGenerateTimeoutMs = 3000;

    /// <summary>Most segments of a model passed to <c>selector.build</c> (the tree depth limit).</summary>
    public const int MaxModelSegments = 256;

    /// <summary>Most rectangles one highlight shows (SPEC F2).</summary>
    public const int MaxHighlightTargets = 50;

    /// <summary>Default and range of <c>highlight.show</c> <c>durationMs</c>.</summary>
    public const int DefaultHighlightDurationMs = 3000;
    public const int MaxHighlightDurationMs = 60000;

    /// <summary>Largest <c>element.screenshot</c> <c>padding</c>.</summary>
    public const int MaxScreenshotPadding = 500;

    /// <summary>Range of <c>element.screenshot</c> <c>maxDimension</c>.</summary>
    public const int MinScreenshotDimension = 16;
    public const int MaxScreenshotDimension = 8192;

    /// <summary>Largest captured area per edge (after padding and clipping).</summary>
    public const int MaxCaptureEdge = 8192;

    /// <summary>Default and maximum of <c>action.*</c> <c>timeoutMs</c> (0 = check once, SPEC-PHASE4 §4.3).</summary>
    public const int DefaultActionTimeoutMs = 5000;
    public const int MaxActionTimeoutMs = 60000;

    /// <summary>Longest <c>action.type</c> text (UTF-16 code units).</summary>
    public const int MaxTypeTextLength = 65536;

    /// <summary>Longest <c>action.sendKeys</c> key string.</summary>
    public const int MaxKeysLength = 256;

    /// <summary>Most entries in <c>tree.watch</c> <c>add</c> or <c>remove</c> per call, and most watched elements per connection.</summary>
    public const int MaxWatchPerConnection = 200;

    /// <summary>Most watched elements in the daemon (all connections).</summary>
    public const int MaxWatchPerDaemon = 1000;

    /// <summary>Most top-level windows with UIA event registrations at the same time.</summary>
    public const int MaxWatchEventWindows = 16;

    /// <summary>Default and range of <c>page.snapshot</c> <c>maxNodes</c> (SPEC-PHASE5 §5.3).</summary>
    public const int DefaultSnapshotNodes = 300;
    public const int MaxSnapshotNodes = 2000;

    /// <summary>Default and range of <c>page.snapshot</c> <c>maxChars</c>.</summary>
    public const int DefaultSnapshotChars = 12000;
    public const int MinSnapshotChars = 1000;
    public const int MaxSnapshotChars = 100000;

    /// <summary>Budget of collecting one snapshot (UIA, CDP and the other drivers together).</summary>
    public const int SnapshotTimeoutMs = 5000;

    /// <summary>Default and range of <c>page.annotatedScreenshot</c> <c>maxMarks</c> (SPEC-PHASE5 §5.4).</summary>
    public const int DefaultScreenshotMarks = 50;
    public const int MaxScreenshotMarks = 200;

    /// <summary>Budget of generating the selector of one recorded step (SPEC-PHASE5 §6.3).</summary>
    public const int RecorderGenerateTimeoutMs = 3000;

    /// <summary>Most steps of one recording (further input is ignored with a warning) and of one <c>code.export</c>.</summary>
    public const int MaxRecordedSteps = 2000;
}
