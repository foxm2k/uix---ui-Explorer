using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Routing;

/// <summary><c>page.snapshot</c> over all drivers (S26, SPEC-PHASE5 §5.1).</summary>
public partial class RoutedElementService
{
    /// <summary>Tech of the OCR driver (strictly opt-in, invariant 22).</summary>
    private const string OcrTech = "ocr";

    /// <summary>
    /// One bulk read of the root's driver (<see cref="IInspectionDriver.GetSubtreeAsync"/>); below host elements with an own window the
    /// stitched foreign content (CDP, Java – the same entry roots as in the tree), each with its own bulk read, replacing the host's own
    /// copy of that content (<see cref="DropHostCopy"/>); with <see cref="SnapshotOptions.IncludeOcr"/> the OCR lines of the root (a host
    /// element) that no element names. A foreign part (or OCR) that fails, goes stale or is not done within
    /// <see cref="SnapshotOptions.ForeignBudget"/> is left out with a <c>PartialResult</c> warning; the root's own driver failing fails the
    /// call. A shallow read (the desktop root) stitches nothing. Nothing is registered here: <see cref="SnapshotCapture.Register"/> gives
    /// ids to the shown elements only.
    /// </summary>
    public async Task<SnapshotCapture> CaptureSnapshotAsync(string elementId, SnapshotOptions options, CancellationToken cancellationToken)
    {
        var (driver, element) = Resolve(elementId);
        ArgumentNullException.ThrowIfNull(options);
        using var parts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.ForeignBudget is { } foreignBudget)
        {
            parts.CancelAfter(foreignBudget < TimeSpan.Zero ? TimeSpan.Zero : foreignBudget);
        }

        var subtree = await ForgetIfStale(elementId, () => driver.GetSubtreeAsync(element.Handle, options.IncludeOffscreen, cancellationToken)).ConfigureAwait(false);
        var warnings = new List<SnapshotWarning>();
        if (subtree.Incomplete)
        {
            warnings.Add(Partial($"The {driver.Tech} subtree is incomplete (too many elements, or parts did not answer)."));
        }

        var root = subtree.Root;
        if (ReferenceEquals(driver, _host) && _foreign.Count > 0 && !subtree.Shallow)
        {
            await StitchSnapshotAsync(root, options.IncludeOffscreen, warnings, parts.Token, cancellationToken).ConfigureAwait(false);
        }

        if (options.IncludeOcr)
        {
            await AddOcrLinesAsync(driver, root, warnings, parts.Token, cancellationToken).ConfigureAwait(false);
        }

        return new SnapshotCapture(root, warnings, RegisterSnapshotElement);
    }

    private async Task StitchSnapshotAsync(
        SnapshotElement root, bool includeOffscreen, List<SnapshotWarning> warnings, CancellationToken parts, CancellationToken cancellationToken)
    {
        foreach (var element in root.SelfAndDescendants().Where(e => string.Equals(e.Tech, _host.Tech, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var window = SnapshotTags.NativeWindowOf(element);
            if (window == 0)
            {
                continue;
            }

            if (parts.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                warnings.Add(Partial("Foreign content was left out: the snapshot budget ran out before all windows were read."));
                return;
            }

            List<(IInspectionDriver Driver, InspectedNode Node)> stitched;
            try
            {
                stitched = await StitchedRootsAsync(window, TreeView.Control, parts).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                warnings.Add(Partial("Foreign content was left out: the snapshot budget ran out before all windows were read."));
                return;
            }

            foreach (var (foreign, entry) in stitched)
            {
                try
                {
                    var part = await foreign.GetSubtreeAsync(entry.Handle, includeOffscreen, parts).ConfigureAwait(false);
                    if (part.Incomplete)
                    {
                        warnings.Add(Partial($"The {foreign.Tech} content of window 0x{window:X} is incomplete."));
                    }

                    DropHostCopy(element, part.Root);
                    element.Children.Add(part.Root);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    warnings.Add(Partial($"The {foreign.Tech} content of window 0x{window:X} was left out: the snapshot budget ran out."));
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    ReportOnce(foreign, window, ex);
                    warnings.Add(Partial($"The {foreign.Tech} content of window 0x{window:X} was left out: {ex.Message}"));
                }
            }
        }
    }

    /// <summary>Tolerance for comparing a host element's rectangle with the stitched content (rounding of scaled rectangles).</summary>
    private const int CopyTolerance = 2;

    /// <summary>
    /// Removes the host driver's own copy of stitched content below <paramref name="host"/>: every host subtree whose rectangle lies
    /// inside the stitched root's (Chromium: UIA's <c>RootWebArea</c> document under the browser window, which would otherwise show every
    /// web element twice, take two marks and – UIA knowing only <c>IsPassword</c> – could show values the CDP part keeps secret).
    /// Browser chrome outside the content area stays.
    /// </summary>
    internal static void DropHostCopy(SnapshotElement host, SnapshotElement stitched)
    {
        if (stitched.Bounds is not { Width: > 0, Height: > 0 } area)
        {
            return;
        }

        var stack = new Stack<SnapshotElement>();
        stack.Push(host);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            element.Children.RemoveAll(child => string.Equals(child.Tech, host.Tech, StringComparison.OrdinalIgnoreCase) &&
                child.Bounds is { Width: > 0, Height: > 0 } b &&
                b.X >= area.X - CopyTolerance && b.Y >= area.Y - CopyTolerance &&
                b.X + b.Width <= area.X + area.Width + CopyTolerance && b.Y + b.Height <= area.Y + area.Height + CopyTolerance);
            foreach (var child in element.Children)
            {
                if (string.Equals(child.Tech, host.Tech, StringComparison.OrdinalIgnoreCase))
                {
                    stack.Push(child);
                }
            }
        }
    }

    /// <summary>OCR lines of the root (SPEC-PHASE5 §5.1): only for a root of the host driver, only with a ready OCR driver.</summary>
    private async Task AddOcrLinesAsync(
        IInspectionDriver driver, SnapshotElement root, List<SnapshotWarning> warnings, CancellationToken parts, CancellationToken cancellationToken)
    {
        if (DriverFor(OcrTech) is not { } ocr || ocr.Status.State != DriverState.Ready)
        {
            var detail = DriverFor(OcrTech)?.Status.Detail;
            warnings.Add(new SnapshotWarning(DiagnosticCodes.TechUnavailable,
                $"OCR is not available{(detail is null ? "" : ": " + detail)}; the snapshot has no ocr:line nodes."));
            return;
        }

        if (!ReferenceEquals(driver, _host) || root.Tag is not INode host || !ocr.SelectorDriver.CanAttachTo(host.Tech))
        {
            warnings.Add(new SnapshotWarning(DiagnosticCodes.TechUnavailable,
                $"OCR reads only below {_host.Tech} elements; the root is a {root.Tech} element, so the snapshot has no ocr:line nodes."));
            return;
        }

        try
        {
            var regions = await ocr.SelectorDriver.AttachAsync(host, Combinator.Descendant, parts).ConfigureAwait(false);
            var lines = new List<SnapshotElement>();
            foreach (var region in regions.Candidates)
            {
                foreach (var line in await ocr.GetChildrenAsync(ocr.FromSelectorNode(region).Handle, TreeView.Control, parts).ConfigureAwait(false))
                {
                    var summary = line.Summary;
                    lines.Add(new SnapshotElement
                    {
                        Tech = ocr.Tech,
                        Role = summary.Role,
                        Name = summary.Name,
                        Process = summary.Process,
                        ProcessId = summary.Pid,
                        Bounds = summary.Rect is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null,
                        IsInteractive = ocr.SelectorDriver.Vocabulary.IsInteractiveRole(summary.Role),
                        Tag = line,
                    });
                }
            }

            SnapshotCompactor.MergeOcrLines(root, lines);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            warnings.Add(Partial("OCR was left out: the snapshot budget ran out."));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Also ElementStale: an OCR region goes stale when the window moved since it was attached; the root itself was just read.
            warnings.Add(Partial($"OCR failed and was left out: {ex.Message}"));
        }
    }

    private string? RegisterSnapshotElement(SnapshotElement element)
    {
        if (DriverFor(element.Tech) is not { } driver)
        {
            return null;
        }

        var node = element.Tag switch
        {
            InspectedNode inspected => inspected,
            INode selectorNode => driver.FromSelectorNode(selectorNode),
            _ => null,
        };
        return node is null ? null : Register(driver, node, null).ElementId;
    }

    private static SnapshotWarning Partial(string message) => new(DiagnosticCodes.PartialResult, message);
}
