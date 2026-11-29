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
/// swallowed together with its key-up; F2 pauses the picker for <see cref="PauseDuration"/> (F2 and its key-up are
/// swallowed, F2 again restarts the pause) and during the pause left clicks reach the application, e.g. to open a menu;
/// injected input always passes through; everything else passes.
/// After <see cref="Complete"/> no new events are produced, but pending releases are still swallowed
/// so the target never sees an orphaned button-up/key-up.
/// </summary>
/// <param name="clock">Milliseconds of a monotonic clock (default <see cref="Environment.TickCount64"/>; tests pass their own).</param>
public sealed class PickerInputFilter(Func<long>? clock = null)
{
    public const int VkEscape = 0x1B;
    public const int VkF2 = 0x71;

    /// <summary>Length of the F2 pause (SPEC §3: 3 s).</summary>
    public static readonly TimeSpan PauseDuration = TimeSpan.FromSeconds(3);

    private readonly Func<long> _clock = clock ?? (static () => Environment.TickCount64);
    private bool _leftPending;
    private bool _escPending;
    private bool _f2Pending;
    private long _pausedUntil = long.MinValue;

    public bool IsCompleted { get; private set; }

    public bool HasPendingRelease => _leftPending || _escPending || _f2Pending;

    /// <summary>True while an F2 pause runs.</summary>
    public bool IsPaused => _clock() < _pausedUntil;

    public void Complete() => IsCompleted = true;

    public FilterDecision OnMouse(MouseInput input, int x, int y, bool injected)
    {
        switch (input)
        {
            case MouseInput.Move:
                return IsCompleted ? FilterDecision.Pass : new FilterDecision(false, new PickerInputEvent(PickerInputKind.Move, x, y));

            case MouseInput.LeftDown:
                if (injected || IsCompleted || IsPaused)
                {
                    return FilterDecision.Pass; // during an F2 pause the click opens menus etc. in the application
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
        if (virtualKey == VkF2)
        {
            return OnF2(input, injected);
        }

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

    private FilterDecision OnF2(KeyInput input, bool injected)
    {
        if (input == KeyInput.Down)
        {
            if (_f2Pending)
            {
                return FilterDecision.SwallowOnly; // auto-repeat
            }

            if (injected || IsCompleted)
            {
                return FilterDecision.Pass;
            }

            _f2Pending = true;
            _pausedUntil = _clock() + (long)PauseDuration.TotalMilliseconds;
            return new FilterDecision(true, new PickerInputEvent(PickerInputKind.Pause, 0, 0));
        }

        if (_f2Pending)
        {
            _f2Pending = false;
            return FilterDecision.SwallowOnly;
        }

        return FilterDecision.Pass;
    }
}
