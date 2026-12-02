namespace Uix.Protocol.Dtos;

public sealed record PickerStartParams
{
    /// <summary>
    /// Preferred driver while hovering (SPEC-PHASE3 §3.5, capability <c>multitech</c>): where it has no element, the picker shows
    /// the UIA element. Absent = the router decides (a <c>primary</c> claim, else UIA).
    /// </summary>
    public string? Tech { get; init; }
}

public sealed record PickerCancelParams;

public sealed record PickerHoverNotification
{
    public required NodeSummary Node { get; init; }
}

public sealed record PickerPickedNotification
{
    public required NodeSummary Node { get; init; }

    /// <summary>
    /// Control-View path from the desktop down to and including <see cref="Node"/> (same as <c>tree.ancestors</c>).
    /// Empty if the path could not be determined (e.g. the element vanished right after the pick).
    /// </summary>
    public required IReadOnlyList<NodeSummary> Ancestors { get; init; }

    /// <summary>Generated selector (as <c>selector.generate</c>); absent if generation failed or took too long.</summary>
    public string? Selector { get; init; }

    /// <summary>The generator validated that <see cref="Selector"/> matches exactly this element.</summary>
    public bool? Unique { get; init; }

    /// <summary>Model of <see cref="Selector"/> for the attribute panel; absent together with <see cref="Selector"/>.</summary>
    public SelectorModel? Model { get; init; }
}

/// <summary>
/// The user pressed F2: for <see cref="DurationMs"/> the picker does not follow the mouse and clicks reach the application
/// (e.g. to open a menu); afterwards picking resumes where the mouse is. F2 again restarts the pause.
/// </summary>
public sealed record PickerPausedNotification
{
    public required int DurationMs { get; init; }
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
