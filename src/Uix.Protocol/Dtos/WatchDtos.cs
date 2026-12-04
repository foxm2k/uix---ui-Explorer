namespace Uix.Protocol.Dtos;

/// <summary>
/// Changes the connection's watch set (SPEC-PHASE5 §3, capability <c>treeWatch</c>). Idempotent: adding a watched or removing an
/// unwatched id changes nothing. Changes after the response are reported as <c>tree.changed</c>.
/// </summary>
public sealed record TreeWatchParams
{
    /// <summary>Elements to watch (their children and their own summary); at most 200 entries per call.</summary>
    public IReadOnlyList<string>? Add { get; init; }

    /// <summary>Elements to stop watching; at most 200 entries per call.</summary>
    public IReadOnlyList<string>? Remove { get; init; }

    /// <summary>View of the children lists (default: the set's current view, initially <c>control</c>); replaces the view of every watched node.</summary>
    public TreeView? View { get; init; }
}

public sealed record TreeWatchResult
{
    /// <summary>Number of watched elements of this connection after the call.</summary>
    public required int Watched { get; init; }

    /// <summary>Elements of <see cref="TreeWatchParams.Add"/> that are not watched, with the reason; absent if none.</summary>
    public IReadOnlyList<WatchRejection>? Rejected { get; init; }
}

public enum WatchRejectionReason
{
    /// <summary>Unknown or expired elementId, or the element no longer exists.</summary>
    Stale,

    /// <summary>A limit is reached (200 per connection, 1000 per daemon, event registrations in 16 top-level windows).</summary>
    Limit,

    /// <summary>The element's driver cannot be watched (e.g. it is not ready).</summary>
    Unsupported,
}

public sealed record WatchRejection
{
    public required string ElementId { get; init; }

    public required WatchRejectionReason Reason { get; init; }
}

/// <summary>Empties the connection's watch set.</summary>
public sealed record TreeUnwatchParams;

public enum TreeChangeKind
{
    /// <summary>The children list changed (added, removed, reordered or renamed children): reload <c>tree.children</c>.</summary>
    Children,

    /// <summary>The element's own summary changed; the fresh one is in <see cref="TreeChange.Node"/>.</summary>
    Updated,

    /// <summary>The element no longer exists; it left the watch set.</summary>
    Removed,
}

public sealed record TreeChange
{
    public required string ElementId { get; init; }

    public required TreeChangeKind Kind { get; init; }

    /// <summary>The fresh summary (only with <see cref="TreeChangeKind.Updated"/>).</summary>
    public NodeSummary? Node { get; init; }
}

/// <summary>Changes of watched elements, only to the connection that watches them (SPEC-PHASE5 §3.5).</summary>
public sealed record TreeChangedNotification
{
    public required IReadOnlyList<TreeChange> Changes { get; init; }

    /// <summary>Too many changes at once (event storm): reload every watched element.</summary>
    public bool? Resync { get; init; }
}
