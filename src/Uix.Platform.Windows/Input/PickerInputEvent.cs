namespace Uix.Platform.Windows.Input;

public enum PickerInputKind
{
    Move,
    Click,
    Cancel,
}

/// <summary>Picker input in physical screen pixels (coordinates are 0 for <see cref="PickerInputKind.Cancel"/>).</summary>
public readonly record struct PickerInputEvent(PickerInputKind Kind, int X, int Y);
