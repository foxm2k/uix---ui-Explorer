using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Elements;

/// <summary>
/// Element lookups by opaque <c>elementId</c> (real implementation: the driver router <c>RoutedElementService</c> + <see cref="ElementRegistry"/>).
/// Failures are reported as exceptions that the RPC layer maps to protocol errors:
/// <see cref="ElementStaleException"/> (unknown/expired id or vanished element),
/// <see cref="ElementAccessDeniedException"/> (UIPI) and <see cref="TimeoutException"/>.
/// </summary>
public interface IElementService
{
    /// <returns><c>null</c> if there is no (non-excluded) element at that point.</returns>
    Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken);

    /// <summary>The element with the keyboard focus, registered (recorder, S27); default: unknown.</summary>
    Task<LocatedNode?> FocusedAsync(CancellationToken cancellationToken) => Task.FromResult<LocatedNode?>(null);

    /// <summary>
    /// Hit test with a driver choice (SPEC-PHASE3 §3.5): <paramref name="tech"/> <c>null</c> = the router decides; otherwise
    /// <paramref name="strict"/> returns only that driver's element (<c>element.fromPoint</c>), else it is a preference with the
    /// host's element as fallback (picker).
    /// </summary>
    /// <exception cref="UnsupportedTechException">No such driver, or it is not ready.</exception>
    Task<LocatedNode?> FromPointAsync(int x, int y, string? tech, bool strict, CancellationToken cancellationToken) =>
        tech is null || string.Equals(tech, Drivers.DefaultTech, StringComparison.OrdinalIgnoreCase)
            ? FromPointAsync(x, y, cancellationToken)
            : throw new UnsupportedTechException($"No driver for tech '{tech}'. Available: {string.Join(", ", Drivers.All.Select(d => d.Tech))}.");

    /// <summary>All configured drivers with their state (<c>system.hello</c>).</summary>
    IReadOnlyList<DriverStatus> DriverStatuses => Drivers.All.Select(d => new DriverStatus
    {
        Tech = d.Tech,
        State = d.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
        Detail = d.Availability.Reason,
    }).ToArray();

    /// <summary>One root per driver (UIA: the desktop).</summary>
    Task<IReadOnlyList<NodeSummary>> GetRootsAsync(TreeView view, CancellationToken cancellationToken);

    Task<ChildrenPage> GetChildrenAsync(string elementId, TreeView view, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>Path from the root down to and including the element.</summary>
    Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, TreeView view, CancellationToken cancellationToken);

    Task<ElementPropertiesResult> GetPropertiesAsync(string elementId, CancellationToken cancellationToken);

    /// <summary>Fresh summary of a registered element (e.g. its current rectangle for a highlight).</summary>
    Task<NodeSummary> DescribeAsync(string elementId, CancellationToken cancellationToken);

    /// <summary>Selector drivers (v1: <c>uia</c>, the default tech). Their nodes can be passed to <see cref="Register"/>.</summary>
    DriverRegistry Drivers { get; }

    /// <summary>Gives a node found by one of the <see cref="Drivers"/> an <c>elementId</c>.</summary>
    NodeSummary Register(INode node);

    /// <summary>Fresh snapshot of a registered element as a node of its driver (for the generator).</summary>
    Task<INode> ResolveNodeAsync(string elementId, CancellationToken cancellationToken);

    /// <summary>
    /// Prepares watching a registered element (<c>tree.watch</c>, SPEC-PHASE5 §3.2): group and, with <paramref name="events"/>, the
    /// driver's event subscription. Default: no events, grouped by process.
    /// </summary>
    /// <exception cref="ElementStaleException">Unknown id or vanished element.</exception>
    async Task<WatchTarget> PrepareWatchAsync(string elementId, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        var node = await DescribeAsync(elementId, cancellationToken).ConfigureAwait(false);
        return new WatchTarget($"{node.Tech}:pid:{node.Pid}", null);
    }

    /// <summary>
    /// Fresh summary and children fingerprints of a watched element for the diff (SPEC-PHASE5 §3.3). Default: <see cref="DescribeAsync"/>
    /// plus <see cref="GetChildrenAsync"/> (registers the children).
    /// </summary>
    /// <exception cref="ElementStaleException">Unknown id or vanished element.</exception>
    async Task<WatchState> CaptureWatchStateAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        var node = await DescribeAsync(elementId, cancellationToken).ConfigureAwait(false);
        var children = await GetChildrenAsync(elementId, view, 0, Protocol.ProtocolLimits.MaxChildrenLimit, cancellationToken).ConfigureAwait(false);
        return new WatchState(node, children.Nodes.Select(c => WatchFingerprint.Of(c.ElementId, c)).ToArray());
    }

    /// <summary>
    /// The subtree of a registered element for <c>page.snapshot</c> (SPEC-PHASE5 §5): one bulk read per driver, stitched foreign
    /// content, optionally OCR lines. Default (test services without drivers): <see cref="DescribeAsync"/> plus
    /// <see cref="GetChildrenAsync"/> recursively, every node registered.
    /// </summary>
    /// <exception cref="ElementStaleException">Unknown id or vanished element.</exception>
    async Task<SnapshotCapture> CaptureSnapshotAsync(string elementId, SnapshotOptions options, CancellationToken cancellationToken)
    {
        var warnings = new List<SnapshotWarning>();
        if (options.IncludeOcr)
        {
            warnings.Add(new SnapshotWarning("TechUnavailable", "OCR is not available in this daemon; the snapshot has no ocr:line nodes."));
        }

        var root = await DescribeAsync(elementId, cancellationToken).ConfigureAwait(false);
        var rootElement = ToSnapshotElement(root);
        var stack = new Stack<SnapshotElement>();
        stack.Push(rootElement);
        var count = 1;
        while (stack.Count > 0 && count < MaxDefaultSnapshotElements)
        {
            var element = stack.Pop();
            var summary = (NodeSummary)element.Tag!;
            var page = await GetChildrenAsync(summary.ElementId, TreeView.Control, 0, Protocol.ProtocolLimits.MaxChildrenLimit, cancellationToken).ConfigureAwait(false);
            foreach (var child in page.Nodes)
            {
                count++;
                element.Children.Add(ToSnapshotElement(child));
            }

            for (var i = element.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(element.Children[i]);
            }
        }

        return new SnapshotCapture(rootElement, warnings, e => (e.Tag as NodeSummary)?.ElementId);

        SnapshotElement ToSnapshotElement(NodeSummary node) => new()
        {
            Tech = node.Tech,
            Role = node.Role,
            Name = node.Name,
            Process = node.Process,
            ProcessId = node.Pid,
            Bounds = node.Rect is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null,
            States = node.IsOffscreen ? SnapshotStates.Offscreen : SnapshotStates.None,
            IsInteractive = Drivers.TryGet(node.Tech, out var driver) && driver.Vocabulary.IsInteractiveRole(node.Role),
            Tag = node,
        };
    }

    /// <summary>Most elements of the default <see cref="CaptureSnapshotAsync"/>.</summary>
    const int MaxDefaultSnapshotElements = 5000;

    /// <summary>Keeps a registered element from LRU eviction while it is watched; <c>false</c> if the id is unknown.</summary>
    bool Pin(string elementId) => true;

    /// <summary>Releases one <see cref="Pin"/>.</summary>
    void Unpin(string elementId)
    {
    }
}

/// <summary>Fingerprint of a child row for the watch diff: identity plus what a tree row shows (no rectangle: scrolling is no change).</summary>
public static class WatchFingerprint
{
    public static string Of(string identity, NodeSummary node) =>
        string.Join('\u001f', identity, node.Role, node.Name, node.AutomationId, node.ClassName, node.HasChildren?.ToString() ?? "");
}

/// <summary>A captured snapshot subtree (before compaction) and how to give its shown elements an <c>elementId</c>.</summary>
/// <param name="Register">Registers an element of <paramref name="Root"/> and returns its <c>elementId</c> (<c>null</c> = none).</param>
public sealed record SnapshotCapture(
    SnapshotElement Root, IReadOnlyList<SnapshotWarning> Warnings, Func<SnapshotElement, string?> Register);

/// <summary>Driver data of a captured snapshot element.</summary>
public static class SnapshotTags
{
    /// <summary>The element's own native window (from the driver handle in <see cref="SnapshotElement.Tag"/>), 0 = none or unknown.</summary>
    public static long NativeWindowOf(SnapshotElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Tag switch
        {
            InspectedNode node => node.NativeWindow,
            INode node => node.NativeWindow,
            _ => 0,
        };
    }
}

/// <summary>A warning of a snapshot (code like <c>PartialResult</c> or <c>TechUnavailable</c>).</summary>
public sealed record SnapshotWarning(string Code, string Message);

/// <param name="IdentityKey">Stable per element; used to detect "hovered element changed".</param>
public sealed record LocatedNode(NodeSummary Node, string IdentityKey);

/// <param name="Total">Number of children in the view, independent of paging.</param>
public sealed record ChildrenPage(IReadOnlyList<NodeSummary> Nodes, int Total);
