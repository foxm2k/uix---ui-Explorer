namespace Uix.Platform.Windows.Input;

public enum PickerInputKind
{
    Move,
    Click,
    Cancel,

    /// <summary>F2: pause the picker for <see cref="PickerInputFilter.PauseDuration"/> (clicks reach the application).</summary>
    Pause,
}

/// <summary>Picker input in physical screen pixels (coordinates are 0 for <see cref="PickerInputKind.Cancel"/> and <see cref="PickerInputKind.Pause"/>).</summary>
public readonly record struct PickerInputEvent(PickerInputKind Kind, int X, int Y);
