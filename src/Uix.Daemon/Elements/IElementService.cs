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
}

/// <param name="IdentityKey">Stable per element; used to detect "hovered element changed".</param>
public sealed record LocatedNode(NodeSummary Node, string IdentityKey);

/// <param name="Total">Number of children in the view, independent of paging.</param>
public sealed record ChildrenPage(IReadOnlyList<NodeSummary> Nodes, int Total);
