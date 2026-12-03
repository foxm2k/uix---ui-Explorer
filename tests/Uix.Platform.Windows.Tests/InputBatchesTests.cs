using Uix.Platform.Windows.Input;

namespace Uix.Platform.Windows.Tests;

/// <summary>The SendInput batches of hardware actions (SPEC-PHASE4 §5.3, §5.4, §5.9, probe P3), deterministic.</summary>
public sealed class InputBatchesTests
{
    private static readonly ScreenRect Screen = new(0, 0, 2560, 1440);
    private const NativeMouseFlags Abs = NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk;

    [Theory]
    [InlineData(0, 0, 2560, 0)]
    [InlineData(1, 0, 2560, 26)]
    [InlineData(1279, 0, 2560, 32743)]
    [InlineData(2559, 0, 2560, 65511)]
    [InlineData(700, 0, 1366, 33584)]
    [InlineData(-1920, -1920, 4480, 0)]
    [InlineData(0, -1920, 4480, 28087)]
    public void Coordinates_are_normalised_with_the_ceiling_formula(int value, int origin, int extent, int expected) =>
        Assert.Equal(expected, InputBatches.Normalize(value, origin, extent));

    [Fact]
    public void Every_pixel_maps_back_to_itself()
    {
        // Probe P3: Windows computes floor(n * w / 65536); ceil(x * 65536 / w) hits every pixel exactly (rounding variants did not).
        foreach (var (origin, extent) in new[] { (0, 2560), (0, 1440), (0, 1366), (-1920, 4480), (0, 3839), (-1280, 2560) })
        {
            for (var x = origin; x < origin + extent; x++)
            {
                var n = InputBatches.Normalize(x, origin, extent);
                Assert.InRange(n, 0, 65535);
                Assert.Equal(x, InputBatches.Denormalize(n, origin, extent));
            }
        }
    }

    [Fact]
    public void Coordinates_outside_the_virtual_screen_are_clamped()
    {
        Assert.Equal(0, InputBatches.Normalize(-50, 0, 100));
        Assert.Equal(InputBatches.Normalize(99, 0, 100), InputBatches.Normalize(500, 0, 100));
    }

    [Fact]
    public void A_click_is_move_down_up_in_one_batch()
    {
        var batch = InputBatches.Click(new ScreenPoint(1280, 720), MouseButtonKind.Left, 1, InputModifiers.None, Screen);
        Assert.Equal(3, batch.Count);
        Assert.Equal(NativeMouseFlags.Move | Abs, batch[0].MouseFlags);
        Assert.Equal(NativeMouseFlags.LeftDown | Abs, batch[1].MouseFlags);
        Assert.Equal(NativeMouseFlags.LeftUp | Abs, batch[2].MouseFlags);
        Assert.All(batch, i => Assert.Equal((32768, 32768), (i.Dx, i.Dy)));
    }

    [Fact]
    public void Double_right_click_with_modifiers_presses_and_releases_everything_in_the_same_batch()
    {
        var batch = InputBatches.Click(new ScreenPoint(10, 20), MouseButtonKind.Right, 2, InputModifiers.Ctrl | InputModifiers.Shift, Screen);
        Assert.Equal(
            ["key 0x11 down", "key 0x10 down", "move", "RightDown", "RightUp", "RightDown", "RightUp", "key 0x10 up", "key 0x11 up"],
            batch.Select(Describe));
        Assert.Empty(InputBatches.ReleasesAfter(batch, batch.Count));
    }

    [Fact]
    public void Middle_click_uses_the_middle_button()
    {
        var batch = InputBatches.Click(new ScreenPoint(10, 20), MouseButtonKind.Middle, 1, InputModifiers.Alt, Screen);
        Assert.Equal(["key 0x12 down", "move", "MiddleDown", "MiddleUp", "key 0x12 up"], batch.Select(Describe));
    }

    [Fact]
    public void Chords_repeat_the_key_between_modifier_down_and_up()
    {
        var batch = InputBatches.Chord(KeyboardMap.KeyOf("Tab"), InputModifiers.Shift, 3);
        Assert.Equal(
            ["key 0x10 down", "key 0x09 down", "key 0x09 up", "key 0x09 down", "key 0x09 up", "key 0x09 down", "key 0x09 up", "key 0x10 up"],
            batch.Select(Describe));
    }

    [Fact]
    public void Navigation_keys_are_extended_keys()
    {
        Assert.True(KeyboardMap.KeyOf("Delete").Extended);
        Assert.True(KeyboardMap.KeyOf("Left").Extended);
        Assert.False(KeyboardMap.KeyOf("Enter").Extended);
        var batch = InputBatches.Chord(KeyboardMap.KeyOf("End"), InputModifiers.Ctrl);
        Assert.Equal(NativeKeyFlags.ExtendedKey, batch[1].KeyFlags);
        Assert.Equal(NativeKeyFlags.ExtendedKey | NativeKeyFlags.KeyUp, batch[2].KeyFlags);
    }

    [Fact]
    public void Letters_and_digits_use_layout_independent_virtual_keys()
    {
        Assert.Equal(0x41, KeyboardMap.KeyOf("A").Code);
        Assert.Equal(0x5A, KeyboardMap.KeyOf("Z").Code);
        Assert.Equal(0x30, KeyboardMap.KeyOf("0").Code);
        Assert.Equal(0x70, KeyboardMap.KeyOf("F1").Code);
        Assert.Equal(0x87, KeyboardMap.KeyOf("F24").Code);
        Assert.False(KeyboardMap.TryKeyOf("Win", out _));
        Assert.False(KeyboardMap.TryKeyOf("LWin", out _));
        Assert.False(KeyboardMap.TryKeyOf("PrintScreen", out _));
        Assert.Throws<ArgumentException>(() => KeyboardMap.KeyOf("CapsLock"));
    }

    [Fact]
    public void Text_is_unicode_per_utf16_unit_with_enter_and_tab()
    {
        var batch = InputBatches.Text("ä😀\r\nb\tc\rd");
        var units = batch.Where(i => i.IsUnicode && !i.IsKeyUp).Select(i => (char)i.Scan).ToArray();
        Assert.Equal("ä😀bcd", new string(units));
        Assert.All(batch.Where(i => i.IsUnicode), i => Assert.Equal(0, i.VirtualKey));
        Assert.Equal(2, batch.Count(i => i.VirtualKey == KeyboardMap.Return && !i.IsKeyUp)); // \r\n and the lone \r
        Assert.Single(batch, i => i.VirtualKey == KeyboardMap.Tab && !i.IsKeyUp);
        Assert.Empty(InputBatches.ReleasesAfter(batch, batch.Count));
        Assert.Equal(batch.Count / 2, batch.Count(i => i.IsKeyUp));
    }

    [Fact]
    public void Text_chunks_never_split_a_surrogate_pair_or_crlf()
    {
        var text = new string('a', 31) + "😀" + new string('b', 30) + "\r\n" + "c";
        var chunks = InputBatches.TextChunks(text);
        Assert.Equal(text, string.Concat(chunks));
        Assert.All(chunks, c => Assert.InRange(c.Length, 1, InputBatches.MaxTextChunk));
        Assert.All(chunks, c => Assert.False(char.IsHighSurrogate(c[^1])));
        Assert.All(chunks, c => Assert.False(char.IsLowSurrogate(c[0])));
        Assert.DoesNotContain(chunks, c => c.EndsWith('\r'));
        Assert.Equal(31, chunks[0].Length);
        Assert.Equal(3, InputBatches.TextChunks(new string('x', 65)).Count);
    }

    [Fact]
    public void A_partly_inserted_batch_releases_what_it_pressed_in_reverse_order()
    {
        var batch = InputBatches.Click(new ScreenPoint(10, 20), MouseButtonKind.Left, 1, InputModifiers.Ctrl | InputModifiers.Alt, Screen);

        // Ctrl, Alt, move, LeftDown went in; LeftUp, Alt up, Ctrl up did not.
        var releases = InputBatches.ReleasesAfter(batch, 4);
        Assert.Equal(["LeftUp", "key 0x12 up", "key 0x11 up"], releases.Select(Describe));
        Assert.Equal(["key 0x11 up"], InputBatches.ReleasesAfter(batch, 1).Select(Describe));
        Assert.Empty(InputBatches.ReleasesAfter(batch, 0));

        var text = InputBatches.Text("xy");
        Assert.Equal(["unicode up"], InputBatches.ReleasesAfter(text, 3).Select(i => i.ToString()));
    }

    [Fact]
    public void Unicode_events_never_print_their_character()
    {
        var text = InputBatches.Text("geheim");
        Assert.All(text, i => Assert.DoesNotContain("g", i.ToString().Replace("unicode", "", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public void Native_input_structures_have_the_x64_size_and_the_same_fields()
    {
        Assert.Equal(40, InputInjector.InputSize);
        var mouse = InputInjector.ToNative(NativeInput.Mouse(123, 456, NativeMouseFlags.Move | Abs));
        Assert.Equal(123, mouse.Anonymous.mi.dx);
        Assert.Equal(456, mouse.Anonymous.mi.dy);
        Assert.Equal(0xC001u, (uint)mouse.Anonymous.mi.dwFlags);
        var unicode = InputInjector.ToNative(NativeInput.Unicode('€', up: true));
        Assert.Equal('€', (char)unicode.Anonymous.ki.wScan);
        Assert.Equal(0, (int)unicode.Anonymous.ki.wVk);
        Assert.Equal(0x6u, (uint)unicode.Anonymous.ki.dwFlags);
        var key = InputInjector.ToNative(NativeInput.Key(0x2E, up: false, extended: true));
        Assert.Equal(0x2E, (int)key.Anonymous.ki.wVk);
        Assert.Equal(0x1u, (uint)key.Anonymous.ki.dwFlags);
    }

    private static string Describe(NativeInput input) => input.Type == NativeInputType.Mouse
        ? (input.MouseFlags & ~Abs) switch
        {
            NativeMouseFlags.Move => "move",
            var flags => flags.ToString(),
        }
        : input.ToString();
}
