using System.Text;
using Uix.Core.Actions;
using Uix.Platform.Windows.Input;

namespace Uix.Daemon.Recorder;

/// <summary>What a key press means to the recorder (SPEC-PHASE5 §6.2).</summary>
public enum RecorderKeyClass
{
    /// <summary>Shift, Ctrl, Alt, Caps Lock: only tracked.</summary>
    Modifier,

    /// <summary>Produces text in a field: counted, never stored as a character unless the field is classified (D14).</summary>
    Printable,

    /// <summary>Edits a field's text (Backspace, Delete, caret movement, clipboard chords): part of the field's value.</summary>
    Editing,

    /// <summary>A named key or chord that becomes a <c>sendKeys</c> step.</summary>
    Named,

    /// <summary>Not recorded: Windows key chords, chords the grammar cannot express or the guard would refuse.</summary>
    Ignored,
}

/// <summary>Pure key classification of the recorder (no Win32 calls; unit-tested).</summary>
public static class RecorderKeys
{
    public const int Backspace = 0x08, Tab = 0x09, Enter = 0x0D, CapsLock = 0x14, Space = 0x20;
    public const int End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Insert = 0x2D, Delete = 0x2E;

    public static bool IsShift(int vk) => vk is 0x10 or 0xA0 or 0xA1;

    public static bool IsCtrl(int vk) => vk is 0x11 or 0xA2 or 0xA3;

    public static bool IsAlt(int vk) => vk is 0x12 or 0xA4 or 0xA5;

    public static bool IsWin(int vk) => vk is 0x5B or 0x5C;

    /// <summary>Keys that type a character on (almost) every layout: letters, digits, space, OEM keys, numpad digits and operators.</summary>
    public static bool ProducesText(int vk) =>
        vk is Space or (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x60 and <= 0x6F and not 0x6C) or (>= 0xBA and <= 0xC0)
            or (>= 0xDB and <= 0xDF) or 0xE2;

    /// <summary>Ctrl and Alt held together count as AltGr: with a text key the key types text.</summary>
    public static RecorderKeyClass Classify(int vk, KeyModifiers held, bool winHeld, bool inField)
    {
        if (IsShift(vk) || IsCtrl(vk) || IsAlt(vk) || vk == CapsLock)
        {
            return RecorderKeyClass.Modifier;
        }

        if (IsWin(vk) || winHeld)
        {
            return RecorderKeyClass.Ignored;
        }

        var ctrl = held.HasFlag(KeyModifiers.Ctrl);
        var alt = held.HasFlag(KeyModifiers.Alt);
        var altGr = ctrl && alt;
        if (ProducesText(vk) && (altGr || (!ctrl && !alt)))
        {
            // Space without a field is a key press (e.g. on a button), not text.
            return inField || vk != Space ? RecorderKeyClass.Printable : Chord(vk, held) is null ? RecorderKeyClass.Ignored : RecorderKeyClass.Named;
        }

        if (inField && IsEditing(vk, held))
        {
            return RecorderKeyClass.Editing;
        }

        return Chord(vk, held) is { } chord && KeyChordParser.BlockedReason(chord) is null ? RecorderKeyClass.Named : RecorderKeyClass.Ignored;
    }

    /// <summary>Keys that only edit the text of a field (their effect is in the field's value).</summary>
    public static bool IsEditing(int vk, KeyModifiers held)
    {
        var ctrl = held.HasFlag(KeyModifiers.Ctrl);
        if (held.HasFlag(KeyModifiers.Alt))
        {
            return false;
        }

        if (vk is Backspace or Delete or Left or Right or Home or End or Insert)
        {
            return true;
        }

        // Clipboard and undo chords (Ctrl+A/C/V/X/Y/Z, also with Shift).
        return ctrl && vk is 'A' or 'C' or 'V' or 'X' or 'Y' or 'Z';
    }

    /// <summary>The chord in the grammar of <c>action.sendKeys</c>; <c>null</c> if the key has no name there.</summary>
    public static KeyChord? Chord(int vk, KeyModifiers held) => KeyboardMap.NameOf(vk) is { } name ? new KeyChord(held, name) : null;
}

/// <summary>
/// Composes dead keys for the translation fallback (probe P-R1 (c)): the translator never stores a dead key, so the recorder keeps
/// the dead key's spacing character and composes it with the next character (combining mark + NFC). A result that is already
/// composed (the target's own pending dead key was still visible) is taken as it is. Never logs (invariant 19).
/// </summary>
public sealed class DeadKeyComposer
{
    private static readonly Dictionary<char, char> s_combining = new()
    {
        ['^'] = '\u0302', ['\u00B4'] = '\u0301', ['`'] = '\u0300', ['~'] = '\u0303', ['\u00A8'] = '\u0308', ['\u00B0'] = '\u030A',
        ['\u00B8'] = '\u0327', ['\u02C7'] = '\u030C', ['\u02D8'] = '\u0306', ['\u02DB'] = '\u0328', ['\u02DD'] = '\u030B',
        ['\u02D9'] = '\u0307', ['\''] = '\u0301', ['"'] = '\u0308',
    };

    private char? _pending;

    public bool HasPending => _pending is not null;

    public void Reset() => _pending = null;

    /// <summary>The text a translated key adds (empty while a dead key waits for its base character).</summary>
    public string Add(TranslatedKey key)
    {
        if (key.Text is not { Length: > 0 } text)
        {
            return "";
        }

        if (key.Dead)
        {
            if (_pending is { } earlier)
            {
                // Two dead keys: Windows types the first one and keeps the second pending.
                _pending = text[0];
                return earlier.ToString();
            }

            _pending = text[0];
            return "";
        }

        if (_pending is not { } dead)
        {
            return text;
        }

        _pending = null;
        if (text == " ")
        {
            return dead.ToString();
        }

        if (text.Length == 1 && s_combining.TryGetValue(dead, out var mark))
        {
            var composed = (text + mark).Normalize(NormalizationForm.FormC);
            if (composed.Length == 1)
            {
                return composed;
            }
        }

        // Already composed by the system (e.g. '\u00EA'), or no composition exists: Windows types both characters.
        return text.Length == 1 && !char.IsAscii(text[0]) && text.Normalize(NormalizationForm.FormD).Length > 1 ? text : dead + text;
    }
}
