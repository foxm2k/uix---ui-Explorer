using System.Diagnostics;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Selectors;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Snapshots;

/// <summary>The root selector does not match exactly one element → <c>InvalidParams</c> with the number of matches (SPEC-PHASE5 §5.1).</summary>
public sealed class SnapshotRootException(string message) : Exception(message);

/// <summary>
/// <c>page.snapshot</c> and <c>page.annotatedScreenshot</c> (S26, SPEC-PHASE5 §5): resolves the root, captures the subtree through the
/// element service (one bulk read per driver), compacts and renders it (<see cref="SnapshotCompactor"/>, <see cref="SnapshotRenderer"/>)
/// or marks it on a screenshot. Only shown or marked elements get an <c>elementId</c>; the capture has a budget of
/// <see cref="ProtocolLimits.SnapshotTimeoutMs"/> (→ <see cref="TimeoutException"/>). Platform-neutral, tested with fakes.
/// </summary>
public sealed class SnapshotService(IElementService elements, SelectorService selectors, ScreenshotService screenshots)
{
    /// <summary>Parameters must already be range-checked by the RPC layer.</summary>
    public async Task<PageSnapshotResult> SnapshotAsync(PageSnapshotParams request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var watch = Stopwatch.StartNew();
        var options = new SnapshotOptions(request.IncludeOffscreen ?? false, request.IncludeOcr ?? false);
        var (rootId, capture) = await CaptureAsync(request.ElementId, request.Selector, options, cancellationToken).ConfigureAwait(false);
        var compact = SnapshotCompactor.Compact(capture.Root, request.IncludeOffscreen ?? false);
        var rendered = SnapshotRenderer.Render(
            compact,
            request.MaxNodes ?? ProtocolLimits.DefaultSnapshotNodes,
            request.MaxChars ?? ProtocolLimits.DefaultSnapshotChars,
            (element, force) => ReferenceEquals(element, capture.Root) ? rootId : capture.Register(element));
        return new PageSnapshotResult
        {
            Text = rendered.Text,
            Nodes = rendered.Nodes.Select(ToDto).ToArray(),
            Total = rendered.Total,
            Truncated = rendered.Truncated,
            DurationMs = (int)watch.ElapsedMilliseconds,
            Diagnostics = Diagnostics(capture),
        };
    }

    /// <summary>Parameters must already be range-checked by the RPC layer.</summary>
    public async Task<AnnotatedScreenshotResult> AnnotatedScreenshotAsync(AnnotatedScreenshotParams request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = new SnapshotOptions(IncludeOffscreen: false, request.IncludeOcr ?? false);
        var (rootId, capture) = await CaptureAsync(request.ElementId, request.Selector, options, cancellationToken).ConfigureAwait(false);
        return await screenshots.CaptureAnnotatedAsync(
            rootId, capture, request.Padding ?? 0, request.MaxDimension, request.MaxMarks ?? ProtocolLimits.DefaultScreenshotMarks, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Kept free of the budget for the root's own read, compaction, rendering and registration: stitched foreign parts and OCR end this
    /// long before the budget and are left out with <c>PartialResult</c> instead of turning the snapshot into a <c>Timeout</c>.
    /// </summary>
    internal static readonly TimeSpan ForeignReserve = TimeSpan.FromMilliseconds(1000);

    /// <summary>Root and subtree within the snapshot budget.</summary>
    private async Task<(string RootId, SnapshotCapture Capture)> CaptureAsync(string? elementId, string? selector, SnapshotOptions options, CancellationToken cancellationToken)
    {
        var budget = TimeSpan.FromMilliseconds(ProtocolLimits.SnapshotTimeoutMs);
        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);
        try
        {
            var rootId = elementId ?? await ResolveRootAsync(selector!, budget, timeout.Token).ConfigureAwait(false);
            options = options with { ForeignBudget = budget - watch.Elapsed - ForeignReserve };
            var capture = await elements.CaptureSnapshotAsync(rootId, options, timeout.Token).ConfigureAwait(false);
            return (rootId, capture);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The snapshot was not complete within {budget.TotalSeconds:0} s.");
        }
    }

    private async Task<string> ResolveRootAsync(string selector, TimeSpan budget, CancellationToken cancellationToken)
    {
        var result = await selectors.ValidateAsync(selector, budget, maxResults: 2, highlight: false, cancellationToken).ConfigureAwait(false);
        if (result.Count != 1 || result.Matches.Count != 1)
        {
            throw new SnapshotRootException(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"The selector matches {result.Count} elements; the root of a snapshot must be exactly one element (make the selector more specific)."));
        }

        return result.Matches[0].ElementId;
    }

    private static SnapshotNode ToDto(RenderedNode node) => new()
    {
        ElementId = node.ElementId,
        Depth = node.Depth,
        Tech = node.Element.Tech,
        Role = node.Element.Role,
        Name = node.Name,
        Value = node.Value,
        States = node.States.Count == 0 ? null : node.States,
        Rect = node.Element.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
    };

    private static IReadOnlyList<Diagnostic> Diagnostics(SnapshotCapture capture) =>
        capture.Warnings.Select(w => new Diagnostic { Severity = DiagnosticSeverity.Warning, Code = w.Code, Message = w.Message, Start = 0, End = 0 }).ToArray();
}
