using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Uix.Platform.Windows.Input;

/// <summary>Held keys for a translation, tracked by the recorder from the hook events (not from the thread's key state).</summary>
[Flags]
public enum TranslatorModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    CapsLock = 8,
}

/// <summary>A translated key: its text, or a dead key's spacing character (<see cref="Dead"/>).</summary>
public readonly record struct TranslatedKey(string? Text, bool Dead)
{
    public static TranslatedKey None => default;

    /// <summary>Without the text (CLAUDE.md invariant 19).</summary>
    public override string ToString() => Text is null ? "none" : Dead ? "dead" : $"<{Text.Length} chars>";
}

/// <summary>
/// Translates keys to characters for the recorder's fallback (fields without a readable value that were classified as not
/// sensitive, SPEC-PHASE5 §6.2). Uses <c>ToUnicodeEx</c> with flag <c>0x4</c>, which leaves the kernel's dead-key state alone
/// (probe P-R1 (c): without it, a translation on another thread destroyed the target's pending <c>^</c>). Dead keys are therefore
/// not composed here: the caller composes them (combining mark + NFC) and also accepts an already composed result.
/// </summary>
public static class KeyTranslator
{
    private const uint DoNotChangeKeyboardState = 0x4;
    private const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkCapital = 0x14;
    private const int VkLShift = 0xA0, VkLControl = 0xA2, VkLMenu = 0xA4, VkRMenu = 0xA5;

    /// <summary>The keyboard layout of the calling thread (tests).</summary>
    internal static unsafe nint CurrentLayout() => (nint)PInvoke.GetKeyboardLayout(0).Value;

    /// <summary>The current Caps Lock toggle (seed of the recorder's own tracking).</summary>
    public static bool CapsLockOn() => (PInvoke.GetKeyState(VkCapital) & 1) != 0;

    public static unsafe TranslatedKey Translate(int virtualKey, int scanCode, TranslatorModifiers modifiers, nint keyboardLayout)
    {
        var state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        if (modifiers.HasFlag(TranslatorModifiers.Shift))
        {
            state[VkShift] = state[VkLShift] = 0x80;
        }

        if (modifiers.HasFlag(TranslatorModifiers.Ctrl))
        {
            state[VkControl] = state[VkLControl] = 0x80;
        }

        if (modifiers.HasFlag(TranslatorModifiers.Alt))
        {
            state[VkMenu] = state[VkLMenu] = 0x80;
        }

        if (modifiers.HasFlag(TranslatorModifiers.Ctrl | TranslatorModifiers.Alt))
        {
            // AltGr = right Alt with a synthesized left Ctrl.
            state[VkRMenu] = 0x80;
        }

        if (modifiers.HasFlag(TranslatorModifiers.CapsLock))
        {
            state[VkCapital] = 0x01;
        }

        var buffer = stackalloc char[8];
        var count = PInvoke.ToUnicodeEx((uint)virtualKey, (uint)scanCode, state, buffer, 8, DoNotChangeKeyboardState, new HKL(keyboardLayout));
        return count switch
        {
            < 0 => new TranslatedKey(new string(buffer, 0, 1), Dead: true),
            0 => TranslatedKey.None,
            _ => new TranslatedKey(new string(buffer, 0, Math.Min(count, 8)), Dead: false),
        };
    }
}
