using System.Globalization;

namespace Uix.Core.Actions;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
}

/// <summary>One chord of <c>action.sendKeys</c>: modifiers plus one key, pressed <see cref="Count"/> times.</summary>
/// <param name="Key">Canonical key name (<see cref="KeyChordParser.Keys"/>), e.g. <c>Enter</c>, <c>F5</c>, <c>A</c>, <c>7</c>.</param>
public sealed record KeyChord(KeyModifiers Modifiers, string Key, int Count = 1)
{
    public override string ToString()
    {
        var text = string.Concat(
            Modifiers.HasFlag(KeyModifiers.Ctrl) ? "Ctrl+" : "",
            Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "",
            Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "",
            Key);
        return Count == 1 ? text : $"{text}*{Count.ToString(CultureInfo.InvariantCulture)}";
    }
}

/// <summary>A parsed key sequence; <see cref="ToString"/> is the canonical text (logged in the audit, never a secret).</summary>
public sealed record KeySequence(IReadOnlyList<KeyChord> Chords)
{
    public override string ToString() => string.Join(' ', Chords);
}

/// <param name="Start">UTF-16 offset of the error.</param>
/// <param name="End">Exclusive end.</param>
/// <param name="Expected">What would have been valid at <paramref name="Start"/> (e.g. <c>key</c>).</param>
public sealed record KeySyntaxError(int Start, int End, string Message, IReadOnlyList<string> Expected);

/// <summary>Either <see cref="Sequence"/> or <see cref="Error"/> is set.</summary>
public sealed record KeyParseResult(KeySequence? Sequence, KeySyntaxError? Error)
{
    public bool Ok => Sequence is not null;
}

/// <summary>
/// Parser of the <c>sendKeys</c> grammar (SPEC-PHASE4 §5.4): <c>chord (ws+ chord)*</c>, <c>chord := (modifier '+')* key ['*' count]</c>.
/// Only Ctrl/Shift/Alt are modifiers; the Windows key is never a valid name (a syntax error with a hint), and keys that act on
/// the shell or other applications (PrintScreen, media keys, lock keys, …) are not part of the grammar at all. Chords that switch
/// or open shell UI (<see cref="BlockedReason(KeyChord)"/>) parse, but the guard refuses them (<c>ActionDenied blockedChord</c>).
/// The mapping to virtual keys lives in the platform layer.
/// </summary>
public static class KeyChordParser
{
    public const int MaxLength = 256;
    public const int MaxCount = 50;

    private static readonly Dictionary<string, string> s_named = BuildNamedKeys();

    private static readonly Dictionary<string, KeyModifiers> s_modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = KeyModifiers.Ctrl,
        ["Control"] = KeyModifiers.Ctrl,
        ["Shift"] = KeyModifiers.Shift,
        ["Alt"] = KeyModifiers.Alt,
    };

    /// <summary>Names that look like keys or modifiers but are never sent (they act on the shell or on other applications).</summary>
    private static readonly HashSet<string> s_neverSent = new(StringComparer.OrdinalIgnoreCase)
    {
        "PrintScreen", "PrtSc", "PrintScrn", "Snapshot", "Pause", "Break", "CapsLock", "NumLock", "ScrollLock",
        "VolumeUp", "VolumeDown", "VolumeMute", "MediaNext", "MediaPrev", "MediaPrevious", "MediaStop", "MediaPlayPause", "MediaPlay",
        "BrowserBack", "BrowserForward", "BrowserRefresh", "BrowserStop", "BrowserSearch", "BrowserFavorites", "BrowserHome",
        "LaunchMail", "LaunchMediaSelect", "LaunchApp1", "LaunchApp2", "Sleep", "Power",
    };

    private static readonly HashSet<string> s_windowsKey = new(StringComparer.OrdinalIgnoreCase)
    {
        "Win", "LWin", "RWin", "Windows", "Meta", "Super", "Cmd", "Command", "OS",
    };

    /// <summary>All canonical key names in a stable order (named keys, then letters, then digits).</summary>
    public static IReadOnlyList<string> Keys { get; } = s_named.Values.Distinct().ToArray();

    public static KeyParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength)
        {
            return Fail(MaxLength, text.Length, $"keys is longer than {MaxLength} characters.", []);
        }

        var chords = new List<KeyChord>();
        var i = 0;
        while (true)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var chord = ParseChord(text, start, i, out var error);
            if (error is not null)
            {
                return new KeyParseResult(null, error);
            }

            chords.Add(chord!);
        }

        return chords.Count == 0
            ? Fail(0, text.Length, "keys is empty; expected e.g. 'Enter', 'Ctrl+S' or 'Tab*3'.", ["key"])
            : new KeyParseResult(new KeySequence(chords), null);
    }

    /// <summary>
    /// Why a chord is never sent (SPEC-PHASE4 §5.4): it switches applications or opens shell UI and would bypass the process
    /// allowlist. <c>null</c> = allowed.
    /// </summary>
    public static string? BlockedReason(KeyChord chord)
    {
        ArgumentNullException.ThrowIfNull(chord);
        var mods = chord.Modifiers;
        if (mods.HasFlag(KeyModifiers.Ctrl) && mods.HasFlag(KeyModifiers.Alt))
        {
            return $"'{chord}' is blocked: Ctrl+Alt chords reach the system (secure attention, AltGr shortcuts of other apps).";
        }

        if (chord.Key == "Tab" && mods.HasFlag(KeyModifiers.Alt))
        {
            return $"'{chord}' is blocked: it switches applications.";
        }

        if (chord.Key == "Escape" && (mods.HasFlag(KeyModifiers.Ctrl) || mods.HasFlag(KeyModifiers.Alt)))
        {
            return $"'{chord}' is blocked: it opens or switches shell UI (Start menu, task manager, window order).";
        }

        return null;
    }

    /// <summary>The first blocked chord of a sequence with its reason, or <c>null</c>.</summary>
    public static string? BlockedReason(KeySequence sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        return sequence.Chords.Select(BlockedReason).FirstOrDefault(r => r is not null);
    }

    private static KeyChord? ParseChord(string text, int start, int end, out KeySyntaxError? error)
    {
        error = null;
        var modifiers = KeyModifiers.None;
        var partStart = start;
        while (true)
        {
            var plus = text.IndexOf('+', partStart, end - partStart);
            var partEnd = plus < 0 ? end : plus;
            var isLast = plus < 0;
            var part = text[partStart..partEnd];
            if (part.Length == 0)
            {
                // A missing key at the end points at the '+' before it.
                error = new KeySyntaxError(isLast ? partStart - 1 : partStart, isLast ? partStart : partStart + 1, isLast
                    ? "Expected a key after '+'."
                    : "Expected a modifier (Ctrl, Shift, Alt) or a key before '+'. Write 'Plus' for the '+' key.", isLast ? ["key"] : ["modifier", "key"]);
                return null;
            }

            if (isLast)
            {
                return ParseKey(text, partStart, partEnd, modifiers, out error);
            }

            if (s_windowsKey.Contains(part))
            {
                error = WindowsKey(partStart, partEnd, part);
                return null;
            }

            if (!s_modifiers.TryGetValue(part, out var modifier))
            {
                error = new KeySyntaxError(partStart, partEnd, $"'{part}' is not a modifier; only Ctrl, Shift and Alt can be combined with '+'.", ["Ctrl", "Shift", "Alt"]);
                return null;
            }

            if (modifiers.HasFlag(modifier))
            {
                error = new KeySyntaxError(partStart, partEnd, $"Modifier '{part}' appears twice in one chord.", ["modifier", "key"]);
                return null;
            }

            modifiers |= modifier;
            partStart = plus + 1;
        }
    }

    private static KeyChord? ParseKey(string text, int start, int end, KeyModifiers modifiers, out KeySyntaxError? error)
    {
        error = null;
        var star = text.IndexOf('*', start, end - start);
        var nameEnd = star < 0 ? end : star;
        var name = text[start..nameEnd];
        var count = 1;
        if (star >= 0)
        {
            var digits = text[(star + 1)..end];
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > MaxCount)
            {
                error = new KeySyntaxError(star + 1, Math.Max(star + 2, end), $"Expected a repeat count from 1 to {MaxCount} after '*'.", ["count"]);
                return null;
            }
        }

        if (name.Length == 0)
        {
            error = new KeySyntaxError(start, Math.Max(start + 1, nameEnd), "Expected a key before '*'.", ["key"]);
            return null;
        }

        if (s_windowsKey.Contains(name))
        {
            error = WindowsKey(start, nameEnd, name);
            return null;
        }

        if (s_modifiers.ContainsKey(name))
        {
            error = new KeySyntaxError(start, nameEnd, $"A modifier needs a key, e.g. '{name}+S'.", ["key"]);
            return null;
        }

        if (s_neverSent.Contains(name))
        {
            error = new KeySyntaxError(start, nameEnd, $"'{name}' is never sent: it acts on the system or other applications.", ["key"]);
            return null;
        }

        if (!s_named.TryGetValue(name, out var canonical))
        {
            var hint = name.Length == 1 ? " Punctuation and text go through action.type." : "";
            error = new KeySyntaxError(start, nameEnd, $"Unknown key '{name}'.{hint}", ["key"]);
            return null;
        }

        return new KeyChord(modifiers, canonical, count);
    }

    private static KeySyntaxError WindowsKey(int start, int end, string name) =>
        new(start, end, $"'{name}': the Windows key is never sent (it opens shell UI and would bypass the process allowlist).", ["Ctrl", "Shift", "Alt"]);

    private static KeyParseResult Fail(int start, int end, string message, IReadOnlyList<string> expected) =>
        new(null, new KeySyntaxError(start, end, message, expected));

    private static Dictionary<string, string> BuildNamedKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string canonical, params string[] aliases)
        {
            keys[canonical] = canonical;
            foreach (var alias in aliases)
            {
                keys[alias] = canonical;
            }
        }

        Add("Enter");
        Add("Tab");
        Add("Escape", "Esc");
        Add("Space");
        Add("Backspace");
        Add("Delete", "Del");
        Add("Insert", "Ins");
        Add("Home");
        Add("End");
        Add("PageUp");
        Add("PageDown");
        Add("Up");
        Add("Down");
        Add("Left");
        Add("Right");
        for (var f = 1; f <= 24; f++)
        {
            Add("F" + f.ToString(CultureInfo.InvariantCulture));
        }

        Add("Apps");
        Add("Plus");
        Add("Minus");
        Add("Comma");
        Add("Period");
        for (var c = 'A'; c <= 'Z'; c++)
        {
            Add(c.ToString());
        }

        for (var d = '0'; d <= '9'; d++)
        {
            Add(d.ToString());
        }

        return keys;
    }
}
