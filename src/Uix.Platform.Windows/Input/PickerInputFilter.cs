namespace Uix.Platform.Windows.Input;

public enum MouseInput
{
    Move,
    LeftDown,
    LeftUp,
}

public enum KeyInput
{
    Down,
    Up,
}

/// <param name="Swallow">If true, the input does not reach the target application.</param>
/// <param name="Event">Picker event to publish, if any.</param>
public readonly record struct FilterDecision(bool Swallow, PickerInputEvent? Event)
{
    public static FilterDecision Pass { get; } = new(false, null);

    public static FilterDecision SwallowOnly { get; } = new(true, null);
}

/// <summary>
/// Pure decision logic of the picker's low-level hooks (no Win32, unit-testable).
/// Rules: a real left click picks and is swallowed together with its button-up; Esc cancels and is
/// swallowed together with its key-up; injected input always passes through; everything else passes.
/// After <see cref="Complete"/> no new events are produced, but pending releases are still swallowed
/// so the target never sees an orphaned button-up/key-up.
/// </summary>
public sealed class PickerInputFilter
{
    public const int VkEscape = 0x1B;

    private bool _leftPending;
    private bool _escPending;

    public bool IsCompleted { get; private set; }

    public bool HasPendingRelease => _leftPending || _escPending;

    public void Complete() => IsCompleted = true;

    public FilterDecision OnMouse(MouseInput input, int x, int y, bool injected)
    {
        switch (input)
        {
            case MouseInput.Move:
                return IsCompleted ? FilterDecision.Pass : new FilterDecision(false, new PickerInputEvent(PickerInputKind.Move, x, y));

            case MouseInput.LeftDown:
                if (injected || IsCompleted)
                {
                    return FilterDecision.Pass;
                }

                _leftPending = true;
                return new FilterDecision(true, new PickerInputEvent(PickerInputKind.Click, x, y));

            case MouseInput.LeftUp:
                if (_leftPending)
                {
                    _leftPending = false;
                    return FilterDecision.SwallowOnly;
                }

                return FilterDecision.Pass;

            default:
                return FilterDecision.Pass;
        }
    }

    public FilterDecision OnKey(KeyInput input, int virtualKey, bool injected)
    {
        if (virtualKey != VkEscape)
        {
            return FilterDecision.Pass;
        }

        if (input == KeyInput.Down)
        {
            if (_escPending)
            {
                return FilterDecision.SwallowOnly; // auto-repeat
            }

            if (injected || IsCompleted)
            {
                return FilterDecision.Pass;
            }

            _escPending = true;
            return new FilterDecision(true, new PickerInputEvent(PickerInputKind.Cancel, 0, 0));
        }

        if (_escPending)
        {
            _escPending = false;
            return FilterDecision.SwallowOnly;
        }

        return FilterDecision.Pass;
    }
}
