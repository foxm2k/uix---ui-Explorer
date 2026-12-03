using System.Globalization;

namespace Uix.Platform.Windows.Input;

public enum NativeInputType
{
    Mouse,
    Keyboard,
}

/// <summary>The <c>MOUSEINPUT.dwFlags</c> values Uix sends (same numbers as <c>MOUSEEVENTF_*</c>).</summary>
[Flags]
public enum NativeMouseFlags : uint
{
    None = 0,
    Move = 0x0001,
    LeftDown = 0x0002,
    LeftUp = 0x0004,
    RightDown = 0x0008,
    RightUp = 0x0010,
    MiddleDown = 0x0020,
    MiddleUp = 0x0040,
    VirtualDesk = 0x4000,
    Absolute = 0x8000,
}

/// <summary>The <c>KEYBDINPUT.dwFlags</c> values Uix sends (same numbers as <c>KEYEVENTF_*</c>).</summary>
[Flags]
public enum NativeKeyFlags : uint
{
    None = 0,
    ExtendedKey = 0x0001,
    KeyUp = 0x0002,
    Unicode = 0x0004,
}

/// <summary>
/// One <c>INPUT</c> structure as Uix builds it, platform-neutral so tests can record and compare batches
/// (<c>FakeInputInjector</c>, SPEC-PHASE4 §14). <see cref="InputInjector"/> copies it field by field into the Win32 struct.
/// Mouse: <see cref="Dx"/>/<see cref="Dy"/> are already normalised absolute coordinates (0…65535, virtual desktop).
/// Keyboard: <see cref="VirtualKey"/> or, with <see cref="NativeKeyFlags.Unicode"/>, the UTF-16 unit in <see cref="Scan"/>.
/// </summary>
public readonly record struct NativeInput(
    NativeInputType Type, int Dx = 0, int Dy = 0, NativeMouseFlags MouseFlags = NativeMouseFlags.None, ushort VirtualKey = 0, ushort Scan = 0,
    NativeKeyFlags KeyFlags = NativeKeyFlags.None)
{
    public bool IsKeyUp => Type == NativeInputType.Keyboard && KeyFlags.HasFlag(NativeKeyFlags.KeyUp);

    public bool IsUnicode => Type == NativeInputType.Keyboard && KeyFlags.HasFlag(NativeKeyFlags.Unicode);

    public static NativeInput Mouse(int dx, int dy, NativeMouseFlags flags) => new(NativeInputType.Mouse, dx, dy, flags);

    public static NativeInput Key(ushort virtualKey, bool up, bool extended = false) =>
        new(NativeInputType.Keyboard, VirtualKey: virtualKey,
            KeyFlags: (up ? NativeKeyFlags.KeyUp : NativeKeyFlags.None) | (extended ? NativeKeyFlags.ExtendedKey : NativeKeyFlags.None));

    public static NativeInput Unicode(char unit, bool up) =>
        new(NativeInputType.Keyboard, Scan: unit, KeyFlags: NativeKeyFlags.Unicode | (up ? NativeKeyFlags.KeyUp : NativeKeyFlags.None));

    /// <summary>Never prints the character of a Unicode event (typed text is a secret, CLAUDE.md invariant 19).</summary>
    public override string ToString() => Type == NativeInputType.Mouse
        ? string.Create(CultureInfo.InvariantCulture, $"mouse {MouseFlags} {Dx},{Dy}")
        : IsUnicode
            ? $"unicode {(IsKeyUp ? "up" : "down")}"
            : string.Create(CultureInfo.InvariantCulture, $"key 0x{VirtualKey:X2} {(IsKeyUp ? "up" : "down")}{(KeyFlags.HasFlag(NativeKeyFlags.ExtendedKey) ? " ext" : "")}");
}

/// <summary>Injects one batch with one <c>SendInput</c> call (real: <see cref="InputInjector"/>; tests: a recorder).</summary>
public interface IInputInjector
{
    /// <returns>How many events of the batch were inserted (fewer = blocked, e.g. by another desktop).</returns>
    int Inject(IReadOnlyList<NativeInput> batch);
}
