namespace Uix.Protocol.Dtos;

/// <summary>Which tree view to walk (SPEC §6.3). Default is <see cref="Control"/>.</summary>
public enum TreeView
{
    /// <summary>Control elements only (the default view of the inspector).</summary>
    Control,

    /// <summary>Every element the provider exposes.</summary>
    Raw,

    /// <summary>Content elements only.</summary>
    Content,
}

public sealed record TreeRootsParams
{
    public TreeView? View { get; init; }
}

/// <summary>One root per driver; for UIA this is the desktop.</summary>
public sealed record TreeRootsResult
{
    public required IReadOnlyList<NodeSummary> Nodes { get; init; }
}

public sealed record TreeChildrenParams
{
    public required string ElementId { get; init; }

    public TreeView? View { get; init; }

    /// <summary>Index of the first child to return (default 0).</summary>
    public int? Offset { get; init; }

    /// <summary>Maximum number of children to return (default and maximum: see SPEC §6.4).</summary>
    public int? Limit { get; init; }
}

public sealed record TreeChildrenResult
{
    public required IReadOnlyList<NodeSummary> Nodes { get; init; }

    /// <summary>Total number of children in this view (independent of offset/limit).</summary>
    public required int Total { get; init; }
}

public sealed record TreeAncestorsParams
{
    public required string ElementId { get; init; }

    public TreeView? View { get; init; }
}

/// <summary>Path from the root (desktop) down to and including the element itself.</summary>
public sealed record TreeAncestorsResult
{
    public required IReadOnlyList<NodeSummary> Nodes { get; init; }
}
