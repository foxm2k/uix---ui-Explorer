namespace Uix.Protocol.Dtos;

public sealed record PickerStartParams;

public sealed record PickerCancelParams;

public sealed record PickerHoverNotification
{
    public required NodeSummary Node { get; init; }
}

/// <summary><c>selector</c>/<c>model</c> follow in S4.</summary>
public sealed record PickerPickedNotification
{
    public required NodeSummary Node { get; init; }

    /// <summary>
    /// Control-View path from the desktop down to and including <see cref="Node"/> (same as <c>tree.ancestors</c>).
    /// Empty if the path could not be determined (e.g. the element vanished right after the pick).
    /// </summary>
    public required IReadOnlyList<NodeSummary> Ancestors { get; init; }
}

public enum PickerCancelReason
{
    /// <summary>The user pressed Esc.</summary>
    User,

    /// <summary>A client called <c>picker.cancel</c>.</summary>
    Request,

    /// <summary>The daemon is shutting down.</summary>
    Shutdown,
}

public sealed record PickerCancelledNotification
{
    public required PickerCancelReason Reason { get; init; }
}
