using Uix.Core.Drivers;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Elements;

/// <summary>
/// Element lookups by opaque <c>elementId</c> (real implementation: UIA driver + <see cref="ElementRegistry"/>).
/// Failures are reported as exceptions that the RPC layer maps to protocol errors:
/// <see cref="Driver.Uia.ElementStaleException"/> (unknown/expired id or vanished element),
/// <see cref="Driver.Uia.ElementAccessDeniedException"/> (UIPI) and <see cref="TimeoutException"/>.
/// </summary>
public interface IElementService
{
    /// <returns><c>null</c> if there is no (non-excluded) element at that point.</returns>
    Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken);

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
