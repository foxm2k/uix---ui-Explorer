namespace Uix.Platform.Windows.Input;

public enum MouseButtonKind
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// Builds the <c>SendInput</c> batches of hardware actions (SPEC-PHASE4 §5.9), pure and deterministic: a click is move + down + up
/// (twice for a double click) with its modifiers in <b>one</b> batch, so Windows mixes no other input in between; every key pressed
/// in a batch is released in the same batch. Coordinates are normalised for <c>MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK</c>
/// with <c>n = ⌈(x − vx) · 65536 / w⌉</c> (probe P3: Windows maps back with <c>⌊n · w / 65536⌋</c>).
/// </summary>
public static class InputBatches
{
    /// <summary>Most UTF-16 units of <c>type</c> per batch; foreground and user input are checked between chunks (SPEC-PHASE4 §5.3).</summary>
    public const int MaxTextChunk = 32;

    /// <summary>Absolute coordinate of <paramref name="value"/> on an axis that starts at <paramref name="origin"/> and has <paramref name="extent"/> pixels.</summary>
    public static int Normalize(int value, int origin, int extent)
    {
        if (extent <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(extent), "The virtual screen has no size.");
        }

        var offset = Math.Clamp((long)value - origin, 0, extent - 1);
        return (int)(((offset * 65536) + extent - 1) / extent); // ceiling for non-negative values
    }

    /// <summary>The pixel Windows derives from a normalised coordinate (for checks and tests).</summary>
    public static int Denormalize(int normalized, int origin, int extent) => origin + (int)((long)normalized * extent / 65536);

    public static NativeInput MoveTo(ScreenPoint point, ScreenRect virtualScreen) =>
        NativeInput.Mouse(
            Normalize(point.X, virtualScreen.X, virtualScreen.Width),
            Normalize(point.Y, virtualScreen.Y, virtualScreen.Height),
            NativeMouseFlags.Move | NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk);

    /// <summary>Modifiers down, move, (down, up) × <paramref name="clicks"/>, modifiers up – one batch.</summary>
    public static IReadOnlyList<NativeInput> Click(
        ScreenPoint point, MouseButtonKind button, int clicks, InputModifiers modifiers, ScreenRect virtualScreen)
    {
        if (clicks is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(clicks), "1 or 2 clicks.");
        }

        var (down, up) = button switch
        {
            MouseButtonKind.Right => (NativeMouseFlags.RightDown, NativeMouseFlags.RightUp),
            MouseButtonKind.Middle => (NativeMouseFlags.MiddleDown, NativeMouseFlags.MiddleUp),
            _ => (NativeMouseFlags.LeftDown, NativeMouseFlags.LeftUp),
        };
        var batch = new List<NativeInput>();
        var mods = KeyboardMap.ModifierKeys(modifiers);
        batch.AddRange(mods.Select(vk => NativeInput.Key(vk, up: false)));
        var move = MoveTo(point, virtualScreen);
        batch.Add(move);
        for (var i = 0; i < clicks; i++)
        {
            batch.Add(move with { MouseFlags = down | NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk });
            batch.Add(move with { MouseFlags = up | NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk });
        }

        batch.AddRange(mods.Reverse().Select(vk => NativeInput.Key(vk, up: true)));
        return batch;
    }

    /// <summary>One chord: modifiers down, the key down/up <paramref name="count"/> times, modifiers up – one batch.</summary>
    public static IReadOnlyList<NativeInput> Chord(VirtualKey key, InputModifiers modifiers, int count = 1)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        var batch = new List<NativeInput>();
        var mods = KeyboardMap.ModifierKeys(modifiers);
        batch.AddRange(mods.Select(vk => NativeInput.Key(vk, up: false)));
        for (var i = 0; i < count; i++)
        {
            batch.Add(NativeInput.Key(key.Code, up: false, key.Extended));
            batch.Add(NativeInput.Key(key.Code, up: true, key.Extended));
        }

        batch.AddRange(mods.Reverse().Select(vk => NativeInput.Key(vk, up: true)));
        return batch;
    }

    /// <summary>
    /// Text as <c>KEYEVENTF_UNICODE</c> down/up per UTF-16 unit (a surrogate pair is two units); <c>\n</c> (and <c>\r\n</c>, a lone
    /// <c>\r</c>) is <c>Enter</c>, <c>\t</c> is <c>Tab</c> (SPEC-PHASE4 §5.3).
    /// </summary>
    public static IReadOnlyList<NativeInput> Text(string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        var batch = new List<NativeInput>(chunk.Length * 2);
        for (var i = 0; i < chunk.Length; i++)
        {
            var c = chunk[i];
            switch (c)
            {
                case '\r' when i + 1 < chunk.Length && chunk[i + 1] == '\n':
                    continue;
                case '\r' or '\n':
                    batch.Add(NativeInput.Key(KeyboardMap.Return, up: false));
                    batch.Add(NativeInput.Key(KeyboardMap.Return, up: true));
                    break;
                case '\t':
                    batch.Add(NativeInput.Key(KeyboardMap.Tab, up: false));
                    batch.Add(NativeInput.Key(KeyboardMap.Tab, up: true));
                    break;
                default:
                    batch.Add(NativeInput.Unicode(c, up: false));
                    batch.Add(NativeInput.Unicode(c, up: true));
                    break;
            }
        }

        return batch;
    }

    /// <summary>Splits text into chunks of at most <paramref name="maxUnits"/> UTF-16 units, never inside a surrogate pair or a <c>\r\n</c>.</summary>
    public static IReadOnlyList<string> TextChunks(string text, int maxUnits = MaxTextChunk)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maxUnits < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(maxUnits), "At least 2 units (a surrogate pair).");
        }

        var chunks = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + maxUnits, text.Length);
            if (end < text.Length && (char.IsHighSurrogate(text[end - 1]) || (text[end - 1] == '\r' && text[end] == '\n')))
            {
                end--;
            }

            chunks.Add(text[start..end]);
            start = end;
        }

        return chunks;
    }

    /// <summary>
    /// The releases still needed after only the first <paramref name="inserted"/> events of <paramref name="batch"/> went in (a
    /// partly blocked batch): every key or button pressed in that prefix and not released there is released again, in reverse
    /// press order. Empty when the prefix is balanced (CLAUDE.md invariant 20: every pressed key is released).
    /// </summary>
    public static IReadOnlyList<NativeInput> ReleasesAfter(IReadOnlyList<NativeInput> batch, int inserted)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var pressed = new List<NativeInput>();
        for (var i = 0; i < Math.Min(inserted, batch.Count); i++)
        {
            var input = batch[i];
            if (input.Type == NativeInputType.Keyboard)
            {
                var index = pressed.FindLastIndex(p => p.Type == NativeInputType.Keyboard && SameKey(p, input));
                if (input.IsKeyUp)
                {
                    if (index >= 0)
                    {
                        pressed.RemoveAt(index);
                    }
                }
                else if (index < 0)
                {
                    pressed.Add(input);
                }
            }
            else if (ButtonDown(input.MouseFlags) is { } down)
            {
                pressed.Add(input with { MouseFlags = down });
            }
            else if (ButtonUp(input.MouseFlags) is { } up)
            {
                var index = pressed.FindLastIndex(p => p.Type == NativeInputType.Mouse && p.MouseFlags == DownOf(up));
                if (index >= 0)
                {
                    pressed.RemoveAt(index);
                }
            }
        }

        var releases = new List<NativeInput>(pressed.Count);
        for (var i = pressed.Count - 1; i >= 0; i--)
        {
            var p = pressed[i];
            releases.Add(p.Type == NativeInputType.Keyboard
                ? p with { KeyFlags = p.KeyFlags | NativeKeyFlags.KeyUp }
                : p with { MouseFlags = UpOf(p.MouseFlags) | NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk });
        }

        return releases;
    }

    private static bool SameKey(NativeInput a, NativeInput b) =>
        a.IsUnicode == b.IsUnicode && (a.IsUnicode ? a.Scan == b.Scan : a.VirtualKey == b.VirtualKey);

    private static NativeMouseFlags? ButtonDown(NativeMouseFlags flags) =>
        flags.HasFlag(NativeMouseFlags.LeftDown) ? NativeMouseFlags.LeftDown
        : flags.HasFlag(NativeMouseFlags.RightDown) ? NativeMouseFlags.RightDown
        : flags.HasFlag(NativeMouseFlags.MiddleDown) ? NativeMouseFlags.MiddleDown
        : null;

    private static NativeMouseFlags? ButtonUp(NativeMouseFlags flags) =>
        flags.HasFlag(NativeMouseFlags.LeftUp) ? NativeMouseFlags.LeftUp
        : flags.HasFlag(NativeMouseFlags.RightUp) ? NativeMouseFlags.RightUp
        : flags.HasFlag(NativeMouseFlags.MiddleUp) ? NativeMouseFlags.MiddleUp
        : null;

    private static NativeMouseFlags DownOf(NativeMouseFlags up) => (NativeMouseFlags)((uint)up >> 1);

    private static NativeMouseFlags UpOf(NativeMouseFlags down) => (NativeMouseFlags)((uint)down << 1);
}
