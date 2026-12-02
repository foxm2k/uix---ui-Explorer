using Uix.Core.Drivers;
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
}

/// <param name="IdentityKey">Stable per element; used to detect "hovered element changed".</param>
public sealed record LocatedNode(NodeSummary Node, string IdentityKey);

/// <param name="Total">Number of children in the view, independent of paging.</param>
public sealed record ChildrenPage(IReadOnlyList<NodeSummary> Nodes, int Total);
