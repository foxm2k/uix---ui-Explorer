namespace Uix.Platform.Windows.Imaging;

/// <summary>
/// A 5 × 7 bitmap font for the digits 0–9 (SPEC-PHASE5 §5.4, D11): managed, without GDI text rendering or any dependency, so the
/// labels of annotated screenshots are pixel-exact and testable. Each glyph row is a 5-bit mask, most significant bit on the left.
/// </summary>
public static class DigitFont
{
    public const int GlyphWidth = 5;
    public const int GlyphHeight = 7;

    /// <summary>Gap between two glyphs, in glyph pixels.</summary>
    public const int Spacing = 1;

    private static readonly byte[][] s_glyphs =
    [
        [0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110], // 0
        [0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110], // 1
        [0b01110, 0b10001, 0b00001, 0b00010, 0b00100, 0b01000, 0b11111], // 2
        [0b11111, 0b00010, 0b00100, 0b00010, 0b00001, 0b10001, 0b01110], // 3
        [0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010], // 4
        [0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110], // 5
        [0b00110, 0b01000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110], // 6
        [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000], // 7
        [0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110], // 8
        [0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00010, 0b01100], // 9
    ];

    /// <summary>Whether pixel (<paramref name="x"/>, <paramref name="y"/>) of the glyph of <paramref name="digit"/> is set.</summary>
    public static bool IsSet(char digit, int x, int y)
    {
        if (digit is < '0' or > '9')
        {
            throw new ArgumentOutOfRangeException(nameof(digit), digit, "Only the digits 0-9 have glyphs.");
        }

        return (uint)x < GlyphWidth && (uint)y < GlyphHeight && (s_glyphs[digit - '0'][y] & (1 << (GlyphWidth - 1 - x))) != 0;
    }

    /// <summary>Size of <paramref name="text"/> in image pixels at <paramref name="scale"/> (without padding).</summary>
    public static (int Width, int Height) Measure(string text, int scale)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 1);
        return text.Length == 0
            ? (0, 0)
            : (((text.Length * GlyphWidth) + ((text.Length - 1) * Spacing)) * scale, GlyphHeight * scale);
    }
}
