using System.Diagnostics;
using Uix.Core.Selectors;
using Uix.Daemon.Elements;
using Uix.Daemon.Highlight;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using CoreDiagnostic = Uix.Core.Selectors.SelectorDiagnostic;
using CoreSeverity = Uix.Core.Selectors.DiagnosticSeverity;
using Diagnostic = Uix.Protocol.Dtos.Diagnostic;
using DiagnosticSeverity = Uix.Protocol.Dtos.DiagnosticSeverity;
using SelectorParseResult = Uix.Protocol.Dtos.SelectorParseResult;

namespace Uix.Daemon.Selectors;

/// <summary>The selector text does not parse (→ <c>SelectorSyntax</c>, -32001, with <c>start/end/expected</c>).</summary>
public sealed class SelectorSyntaxException(CoreDiagnostic diagnostic) : Exception(diagnostic.Message)
{
    public CoreDiagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>The evaluation exceeded <c>timeoutMs</c> (→ <c>Timeout</c>, -32003).</summary>
public sealed class SelectorTimeoutException(string message) : TimeoutException(message);

/// <summary>
/// <c>selector.parse</c> and <c>selector.validate</c> on top of <see cref="Core"/> and the element service's drivers.
/// Platform-independent: tests run it against <c>FakeTree</c>; the daemon against the UIA driver.
/// </summary>
public sealed partial class SelectorService(IElementService elements, HighlightService highlights)
{
    public SelectorParseResult Parse(string text)
    {
        var analysis = SelectorEngine.Analyze(text, elements.Drivers);
        return new SelectorParseResult
        {
            Ok = analysis.Ok,
            Canonical = analysis.Canonical,
            Diagnostics = analysis.Diagnostics.Select(ToDto).ToArray(),
        };
    }

    /// <param name="timeout">Budget for the whole evaluation; single UIA calls are additionally guarded by the watchdog.</param>
    /// <exception cref="SelectorSyntaxException">The text does not parse.</exception>
    /// <exception cref="SelectorTimeoutException">The evaluation took longer than <paramref name="timeout"/>.</exception>
    public async Task<SelectorValidateResult> ValidateAsync(
        string text, TimeSpan timeout, int maxResults, bool highlight, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var analysis = SelectorEngine.Analyze(text, elements.Drivers);
        if (analysis.SyntaxError is { } syntax)
        {
            throw new SelectorSyntaxException(syntax);
        }

        var ast = analysis.Ast!;
        var segmentTexts = SelectorFormatter.FormatSegments(ast, elements.Drivers);
        var anchorTexts = ast.Steps.Select(s => s.Segment.Anchors
            .Select(p => p.Anchor is { } a ? SelectorFormatter.FormatAnchor(a, elements.Drivers) : p.AnchorText ?? "").ToArray()).ToArray();
        var diagnostics = analysis.Diagnostics.ToList();
        if (!analysis.Ok)
        {
            // Semantic errors (unknown key, unsupported tech, invalid regex): nothing is evaluated.
            return Result(0, [], segmentTexts.Select(_ => 0).ToArray(), null, diagnostics, null);
        }

        MatchResult match;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            budget.CancelAfter(timeout);
            try
            {
                match = await SelectorMatcher.MatchAsync(ast, elements.Drivers, MatchOptions.Default, budget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SelectorTimeoutException(
                    $"Evaluating the selector took longer than {timeout.TotalMilliseconds:0} ms (timeoutMs). Narrow it down, e.g. with a window anchor instead of a leading '>>'.");
            }
        }

        diagnostics.AddRange(match.Diagnostics);
        var matches = match.Matches.Take(maxResults).Select(elements.Register).ToArray();

        string? highlightId = null;
        if (highlight)
        {
            var boxes = matches.Take(ProtocolLimits.MaxHighlightTargets)
                .Where(m => m.Rect is { Width: > 0, Height: > 0 } && !m.IsOffscreen)
                .Select(m => new HighlightBox(ToScreenRect(m.Rect!), NodeLabels.For(m)))
                .ToArray();
            if (boxes.Length > 0)
            {
                highlightId = await highlights.ShowAsync(boxes, HighlightService.DefaultColorRgb,
                    TimeSpan.FromMilliseconds(ProtocolLimits.DefaultHighlightDurationMs)).ConfigureAwait(false);
            }
        }

        return Result(match.Matches.Count, matches, match.SegmentCandidates, match.AnchorCounts, diagnostics, highlightId);

        SelectorValidateResult Result(int count, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<int> candidates,
            IReadOnlyList<IReadOnlyList<int>>? anchorCounts, List<CoreDiagnostic> findings, string? id) => new()
        {
            Count = count,
            Truncated = count > nodes.Count,
            DurationMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds),
            Segments = segmentTexts.Select((s, i) => new SegmentResult
            {
                Index = i,
                Text = s,
                Candidates = candidates[i],
                // Only segments with spatial anchors report them (v1 results stay unchanged, SPEC-PHASE2 §2).
                Anchors = anchorTexts[i].Length == 0 ? null : anchorTexts[i].Select((t, p) => new AnchorResult
                {
                    Index = p,
                    Text = t,
                    Candidates = anchorCounts is { } counts && i < counts.Count && p < counts[i].Count ? counts[i][p] : 0,
                }).ToArray(),
            }).ToArray(),
            Matches = nodes,
            Diagnostics = findings.OrderBy(d => d.Span.Start).Select(ToDto).ToArray(),
            HighlightId = id,
        };
    }

    public static Diagnostic ToDto(CoreDiagnostic diagnostic) => new()
    {
        Severity = diagnostic.Severity == CoreSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
        Code = diagnostic.Code,
        Message = diagnostic.Message,
        Start = diagnostic.Span.Start,
        End = diagnostic.Span.End,
    };

    internal static ScreenRect ToScreenRect(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
}
