namespace Uix.Protocol.Dtos;

public sealed record PickerStartParams;

public sealed record PickerCancelParams;

public sealed record PickerHoverNotification
{
    public required NodeSummary Node { get; init; }
}

/// <summary>S1 carries the node only; <c>ancestors</c> (S2) and <c>selector</c>/<c>model</c> (S4) are added later.</summary>
public sealed record PickerPickedNotification
{
    public required NodeSummary Node { get; init; }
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
