using System.Globalization;

namespace Uix.Platform.Windows.Input;

/// <summary>Modifier keys of a chord or click (same values as <c>Uix.Core.Actions.KeyModifiers</c>).</summary>
[Flags]
public enum InputModifiers
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
}

/// <summary>A virtual key and whether it needs <c>KEYEVENTF_EXTENDEDKEY</c>.</summary>
public readonly record struct VirtualKey(ushort Code, bool Extended = false);

/// <summary>
/// Maps the canonical key names of the <c>sendKeys</c> grammar (SPEC-PHASE4 §5.4) to virtual keys. Letters and digits use
/// <c>VK_A…VK_Z</c>/<c>VK_0…VK_9</c>, which do not depend on the keyboard layout; text goes through <c>KEYEVENTF_UNICODE</c>
/// instead (<see cref="InputBatches.Text"/>). The Windows keys and shell keys have no entry and can never be sent.
/// </summary>
public static class KeyboardMap
{
    public const ushort Control = 0x11;
    public const ushort Shift = 0x10;
    public const ushort Menu = 0x12;
    public const ushort Return = 0x0D;
    public const ushort Tab = 0x09;
    public const ushort Delete = 0x2E;
    public const ushort End = 0x23;
    public const ushort LeftWindows = 0x5B;
    public const ushort RightWindows = 0x5C;

    private static readonly Dictionary<string, VirtualKey> s_keys = Build();
    private static readonly Dictionary<int, string> s_names = s_keys
        .GroupBy(k => (int)k.Value.Code)
        .ToDictionary(g => g.Key, g => g.First().Key);

    /// <summary>Every name this map knows (for a contract test against the parser's names).</summary>
    public static IReadOnlyCollection<string> Names => s_keys.Keys;

    /// <exception cref="ArgumentException">Not a key of the grammar.</exception>
    public static VirtualKey KeyOf(string canonicalName)
    {
        ArgumentNullException.ThrowIfNull(canonicalName);
        return s_keys.TryGetValue(canonicalName, out var key)
            ? key
            : throw new ArgumentException($"'{canonicalName}' is not a key of the sendKeys grammar.", nameof(canonicalName));
    }

    public static bool TryKeyOf(string canonicalName, out VirtualKey key) => s_keys.TryGetValue(canonicalName, out key);

    /// <summary>
    /// The grammar's name of a virtual key (the recorder's reverse mapping, S27); <c>null</c> for keys the grammar cannot send
    /// (modifiers, Windows keys, numpad, media keys). Letters and digits map to their layout-independent <c>VK_A…</c>/<c>VK_0…</c>.
    /// </summary>
    public static string? NameOf(int virtualKey) => s_names.GetValueOrDefault(virtualKey);

    /// <summary>Whether the virtual key is a modifier (Shift, Ctrl, Alt with their left/right variants) or a Windows key.</summary>
    public static bool IsModifier(int virtualKey) => virtualKey is Shift or Control or Menu or >= 0xA0 and <= 0xA5 or LeftWindows or RightWindows;

    /// <summary>The modifier keys in press order (Ctrl, Shift, Alt); released in reverse.</summary>
    public static IReadOnlyList<ushort> ModifierKeys(InputModifiers modifiers)
    {
        var keys = new List<ushort>(3);
        if (modifiers.HasFlag(InputModifiers.Ctrl))
        {
            keys.Add(Control);
        }

        if (modifiers.HasFlag(InputModifiers.Shift))
        {
            keys.Add(Shift);
        }

        if (modifiers.HasFlag(InputModifiers.Alt))
        {
            keys.Add(Menu);
        }

        return keys;
    }

    private static Dictionary<string, VirtualKey> Build()
    {
        var keys = new Dictionary<string, VirtualKey>(StringComparer.Ordinal)
        {
            ["Enter"] = new(Return),
            ["Tab"] = new(Tab),
            ["Escape"] = new(0x1B),
            ["Space"] = new(0x20),
            ["Backspace"] = new(0x08),
            ["Delete"] = new(Delete, true),
            ["Insert"] = new(0x2D, true),
            ["Home"] = new(0x24, true),
            ["End"] = new(End, true),
            ["PageUp"] = new(0x21, true),
            ["PageDown"] = new(0x22, true),
            ["Left"] = new(0x25, true),
            ["Up"] = new(0x26, true),
            ["Right"] = new(0x27, true),
            ["Down"] = new(0x28, true),
            ["Apps"] = new(0x5D, true),
            ["Plus"] = new(0xBB),
            ["Minus"] = new(0xBD),
            ["Comma"] = new(0xBC),
            ["Period"] = new(0xBE),
        };
        for (var f = 1; f <= 24; f++)
        {
            keys["F" + f.ToString(CultureInfo.InvariantCulture)] = new((ushort)(0x70 + f - 1));
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            keys[c.ToString()] = new(c);
        }

        for (var d = '0'; d <= '9'; d++)
        {
            keys[d.ToString()] = new(d);
        }

        return keys;
    }
}
