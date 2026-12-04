using System.Globalization;
using System.Text.Json.Nodes;
using Uix.Core.Actions;

namespace Uix.Driver.Cdp.Actions;

/// <summary>A key as <c>Input.dispatchKeyEvent</c> needs it: DOM <c>key</c>/<c>code</c>, Windows virtual key and the typed text.</summary>
/// <param name="Text">What the key types without Ctrl/Alt (<c>null</c> = nothing, e.g. Tab or F5).</param>
/// <param name="ShiftedText">What it types with Shift (letters: upper case).</param>
internal sealed record CdpKey(string Key, string Code, int VirtualKey, string? Text = null, string? ShiftedText = null, string? ShiftedKey = null);

/// <summary>
/// The keys of the <c>sendKeys</c> grammar (SPEC-PHASE4 §5.4) as CDP key events (<c>Input.dispatchKeyEvent</c>): layout-independent
/// like the Windows mapping (letters are <c>KeyA</c>…, digits <c>Digit0</c>…; <c>Plus</c> etc. as on a US layout). Modifiers are sent
/// as their own key events and as the <c>modifiers</c> bit mask (Alt 1, Ctrl 2, Meta 4, Shift 8).
/// </summary>
internal static class CdpKeys
{
    public const int AltBit = 1;
    public const int CtrlBit = 2;
    public const int ShiftBit = 8;

    public static CdpKey Control { get; } = new("Control", "ControlLeft", 0x11);

    public static CdpKey Shift { get; } = new("Shift", "ShiftLeft", 0x10);

    public static CdpKey Alt { get; } = new("Alt", "AltLeft", 0x12);

    private static readonly Dictionary<string, CdpKey> s_named = Build();

    /// <summary>The key of a canonical name from <see cref="KeyChordParser"/>.</summary>
    /// <exception cref="ArgumentException">Not a key of the grammar.</exception>
    public static CdpKey Of(string canonical) =>
        s_named.TryGetValue(canonical, out var key) ? key : throw new ArgumentException($"'{canonical}' is not a key of the sendKeys grammar.", nameof(canonical));

    /// <summary>The CDP <c>modifiers</c> bit mask.</summary>
    public static int Bits(KeyModifiers modifiers) =>
        ((modifiers & KeyModifiers.Alt) != 0 ? AltBit : 0) | ((modifiers & KeyModifiers.Ctrl) != 0 ? CtrlBit : 0) | ((modifiers & KeyModifiers.Shift) != 0 ? ShiftBit : 0);

    /// <summary>The modifier keys of a chord, pressed in this order (released in reverse).</summary>
    public static IReadOnlyList<CdpKey> ModifierKeys(KeyModifiers modifiers)
    {
        var keys = new List<CdpKey>();
        if ((modifiers & KeyModifiers.Ctrl) != 0)
        {
            keys.Add(Control);
        }

        if ((modifiers & KeyModifiers.Alt) != 0)
        {
            keys.Add(Alt);
        }

        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            keys.Add(Shift);
        }

        return keys;
    }

    /// <summary>
    /// The key-down event: <c>keyDown</c> with text if the key types something (no Ctrl/Alt), otherwise <c>rawKeyDown</c>; with
    /// <paramref name="commands"/> (editing commands such as <c>selectAll</c>).
    /// </summary>
    public static JsonObject Down(CdpKey key, int modifiers, params string[] commands)
    {
        var shift = (modifiers & ShiftBit) != 0;
        var types = (modifiers & (CtrlBit | AltBit)) == 0;
        var text = types ? (shift ? key.ShiftedText ?? key.Text : key.Text) : null;
        var down = new JsonObject
        {
            ["type"] = text is null ? "rawKeyDown" : "keyDown",
            ["key"] = shift && key.ShiftedKey is not null ? key.ShiftedKey : key.Key,
            ["code"] = key.Code,
            ["windowsVirtualKeyCode"] = key.VirtualKey,
            ["modifiers"] = modifiers,
        };
        if (text is not null)
        {
            down["text"] = text;
            down["unmodifiedText"] = text;
        }

        if (commands.Length > 0)
        {
            down["commands"] = new JsonArray(commands.Select(c => (JsonNode)c).ToArray());
        }

        return down;
    }

    public static JsonObject Up(CdpKey key, int modifiers) => new()
    {
        ["type"] = "keyUp",
        ["key"] = (modifiers & ShiftBit) != 0 && key.ShiftedKey is not null ? key.ShiftedKey : key.Key,
        ["code"] = key.Code,
        ["windowsVirtualKeyCode"] = key.VirtualKey,
        ["modifiers"] = modifiers,
    };

    private static Dictionary<string, CdpKey> Build()
    {
        var keys = new Dictionary<string, CdpKey>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enter"] = new("Enter", "Enter", 0x0D, "\r", "\r"),
            ["Tab"] = new("Tab", "Tab", 0x09),
            ["Escape"] = new("Escape", "Escape", 0x1B),
            ["Space"] = new(" ", "Space", 0x20, " ", " "),
            ["Backspace"] = new("Backspace", "Backspace", 0x08),
            ["Delete"] = new("Delete", "Delete", 0x2E),
            ["Insert"] = new("Insert", "Insert", 0x2D),
            ["Home"] = new("Home", "Home", 0x24),
            ["End"] = new("End", "End", 0x23),
            ["PageUp"] = new("PageUp", "PageUp", 0x21),
            ["PageDown"] = new("PageDown", "PageDown", 0x22),
            ["Up"] = new("ArrowUp", "ArrowUp", 0x26),
            ["Down"] = new("ArrowDown", "ArrowDown", 0x28),
            ["Left"] = new("ArrowLeft", "ArrowLeft", 0x25),
            ["Right"] = new("ArrowRight", "ArrowRight", 0x27),
            ["Apps"] = new("ContextMenu", "ContextMenu", 0x5D),
            ["Plus"] = new("+", "Equal", 0xBB, "+", "+", "+"),
            ["Minus"] = new("-", "Minus", 0xBD, "-", "_", "_"),
            ["Comma"] = new(",", "Comma", 0xBC, ",", "<", "<"),
            ["Period"] = new(".", "Period", 0xBE, ".", ">", ">"),
        };
        for (var f = 1; f <= 24; f++)
        {
            var name = "F" + f.ToString(CultureInfo.InvariantCulture);
            keys[name] = new CdpKey(name, name, 0x70 + f - 1);
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            var lower = char.ToLowerInvariant(c).ToString();
            keys[c.ToString()] = new CdpKey(lower, "Key" + c, c, lower, c.ToString(), c.ToString());
        }

        for (var d = '0'; d <= '9'; d++)
        {
            keys[d.ToString()] = new CdpKey(d.ToString(), "Digit" + d, d, d.ToString(), d.ToString());
        }

        return keys;
    }
}
