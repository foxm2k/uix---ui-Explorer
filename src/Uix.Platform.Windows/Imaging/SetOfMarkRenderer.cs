namespace Uix.Platform.Windows.Imaging;

/// <summary>A rectangle in image pixels (half-open).</summary>
public readonly record struct ImageBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Intersects(ImageBox other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public bool Inside(int width, int height) => X >= 0 && Y >= 0 && Right <= width && Bottom <= height;
}

/// <summary>A mark to draw: frame around <paramref name="Box"/> (image pixels) with the number <paramref name="Label"/>.</summary>
public sealed record SetOfMark(int Label, ImageBox Box);

/// <summary>Where a mark was drawn: its frame, its label box and the palette colour (0xRRGGBB).</summary>
public sealed record PlacedMark(SetOfMark Mark, ImageBox Frame, ImageBox LabelBox, uint ColorRgb);

/// <summary>
/// Draws Set-of-Mark annotations into 32-bit BGRA pixels (SPEC-PHASE5 §5.4, D11) – after scaling, in image pixels, so the digits stay
/// sharp at model resolution: a 2-pixel frame per mark in a high-contrast palette colour and a label box filled with that colour,
/// white <see cref="DigitFont"/> digits with a dark outline. Labels are placed greedily (outside above the frame, inside at its top,
/// then the right and bottom corners) so that no two labels overlap; frames are drawn first, labels on top. Deterministic and
/// platform-neutral (no GDI), tested pixel by pixel.
/// </summary>
public static class SetOfMarkRenderer
{
    public const int FrameThickness = 2;

    /// <summary>White on all of these has strong contrast (no yellow or cyan).</summary>
    public static IReadOnlyList<uint> Palette { get; } =
    [
        0xE6194B, 0x3CB44B, 0x4363D8, 0xF58231, 0x911EB4, 0x008080, 0xF032E6, 0x9A6324, 0x000075, 0x808000,
    ];

    public const uint DigitRgb = 0xFFFFFF;
    public const uint OutlineRgb = 0x101010;

    /// <summary>Glyph scale for an image: 2 for images whose longest edge is at least 600 px, else 1.</summary>
    public static int GlyphScaleFor(int width, int height) => Math.Max(width, height) >= 600 ? 2 : 1;

    /// <summary>Padding between the label box edge and its digits (room for the outline).</summary>
    public static int PaddingFor(int scale) => scale + 1;

    public static (int Width, int Height) LabelSize(int label, int scale)
    {
        var (w, h) = DigitFont.Measure(Text(label), scale);
        var padding = PaddingFor(scale);
        return (w + (2 * padding), h + (2 * padding));
    }

    /// <summary>Draws <paramref name="marks"/> (colour = palette entry by position) into <paramref name="bgra"/>.</summary>
    public static IReadOnlyList<PlacedMark> Draw(Span<byte> bgra, int width, int height, IReadOnlyList<SetOfMark> marks, int? glyphScale = null)
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bgra.Length < width * height * 4)
        {
            throw new ArgumentException("The pixel buffer is smaller than width and height require.", nameof(bgra));
        }

        var scale = glyphScale ?? GlyphScaleFor(width, height);
        var frames = new List<(SetOfMark Mark, ImageBox Frame, uint Color)>(marks.Count);
        for (var i = 0; i < marks.Count; i++)
        {
            var frame = Clip(marks[i].Box, width, height);
            if (frame.IsEmpty)
            {
                continue;
            }

            var color = Palette[i % Palette.Count];
            frames.Add((marks[i], frame, color));
            DrawFrame(bgra, width, frame, color);
        }

        var placed = new List<PlacedMark>(frames.Count);
        var labels = new List<ImageBox>(frames.Count);
        foreach (var (mark, frame, color) in frames)
        {
            var (lw, lh) = LabelSize(mark.Label, scale);
            var box = Place(frame, lw, lh, width, height, labels);
            labels.Add(box);
            DrawLabel(bgra, width, height, box, Text(mark.Label), scale, color);
            placed.Add(new PlacedMark(mark, frame, box, color));
        }

        return placed;
    }

    /// <summary>Candidate positions in order; the first inside the image without overlapping a placed label wins.</summary>
    internal static ImageBox Place(ImageBox frame, int lw, int lh, int width, int height, IReadOnlyList<ImageBox> taken)
    {
        ImageBox[] candidates =
        [
            new(frame.X, frame.Y - lh, lw, lh),                     // outside, above the top-left corner
            new(frame.X, frame.Y, lw, lh),                          // inside, top-left
            new(frame.Right - lw, frame.Y - lh, lw, lh),            // outside, above the top-right corner
            new(frame.Right - lw, frame.Y, lw, lh),                 // inside, top-right
            new(frame.X, frame.Bottom, lw, lh),                     // outside, below the bottom-left corner
            new(frame.X, frame.Bottom - lh, lw, lh),                // inside, bottom-left
            new(frame.Right - lw, frame.Bottom, lw, lh),            // outside, below the bottom-right corner
            new(frame.Right - lw, frame.Bottom - lh, lw, lh),       // inside, bottom-right
            new(frame.X - lw, frame.Y, lw, lh),                     // left of the frame
            new(frame.Right, frame.Y, lw, lh),                      // right of the frame
        ];
        foreach (var candidate in candidates)
        {
            if (candidate.Inside(width, height) && !taken.Any(candidate.Intersects))
            {
                return candidate;
            }
        }

        // Everything is taken: inside top-left, moved into the image (may overlap; still readable on its own colour).
        return new ImageBox(Math.Clamp(frame.X, 0, Math.Max(0, width - lw)), Math.Clamp(frame.Y, 0, Math.Max(0, height - lh)), lw, lh);
    }

    private static string Text(int label) => label.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static ImageBox Clip(ImageBox box, int width, int height)
    {
        var x0 = Math.Max(box.X, 0);
        var y0 = Math.Max(box.Y, 0);
        var x1 = Math.Min(box.Right, width);
        var y1 = Math.Min(box.Bottom, height);
        return x1 <= x0 || y1 <= y0 ? default : new ImageBox(x0, y0, x1 - x0, y1 - y0);
    }

    private static void DrawFrame(Span<byte> bgra, int width, ImageBox frame, uint color)
    {
        var t = FrameThickness;
        if (frame.Width <= 2 * t || frame.Height <= 2 * t)
        {
            Fill(bgra, width, frame, color);
            return;
        }

        Fill(bgra, width, new ImageBox(frame.X, frame.Y, frame.Width, t), color);
        Fill(bgra, width, new ImageBox(frame.X, frame.Bottom - t, frame.Width, t), color);
        Fill(bgra, width, new ImageBox(frame.X, frame.Y + t, t, frame.Height - (2 * t)), color);
        Fill(bgra, width, new ImageBox(frame.Right - t, frame.Y + t, t, frame.Height - (2 * t)), color);
    }

    private static void DrawLabel(Span<byte> bgra, int width, int height, ImageBox box, string text, int scale, uint color)
    {
        var clipped = Clip(box, width, height);
        if (clipped.IsEmpty)
        {
            return;
        }

        Fill(bgra, width, clipped, color);
        var padding = PaddingFor(scale);
        var originX = box.X + padding;
        var originY = box.Y + padding;

        // Two passes: the dark outline (8-neighbourhood of every set pixel), then the white digits on top.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var glyphX = originX + (i * (DigitFont.GlyphWidth + DigitFont.Spacing) * scale);
                for (var gy = 0; gy < DigitFont.GlyphHeight; gy++)
                {
                    for (var gx = 0; gx < DigitFont.GlyphWidth; gx++)
                    {
                        if (!DigitFont.IsSet(text[i], gx, gy))
                        {
                            continue;
                        }

                        var pixel = new ImageBox(glyphX + (gx * scale), originY + (gy * scale), scale, scale);
                        var target = pass == 0 ? new ImageBox(pixel.X - 1, pixel.Y - 1, scale + 2, scale + 2) : pixel;
                        Fill(bgra, width, Clip(Intersect(target, clipped), width, height), pass == 0 ? OutlineRgb : DigitRgb);
                    }
                }
            }
        }
    }

    private static ImageBox Intersect(ImageBox a, ImageBox b)
    {
        var x0 = Math.Max(a.X, b.X);
        var y0 = Math.Max(a.Y, b.Y);
        var x1 = Math.Min(a.Right, b.Right);
        var y1 = Math.Min(a.Bottom, b.Bottom);
        return x1 <= x0 || y1 <= y0 ? default : new ImageBox(x0, y0, x1 - x0, y1 - y0);
    }

    private static void Fill(Span<byte> bgra, int width, ImageBox box, uint rgb)
    {
        if (box.IsEmpty)
        {
            return;
        }

        var b = (byte)(rgb & 0xFF);
        var g = (byte)((rgb >> 8) & 0xFF);
        var r = (byte)((rgb >> 16) & 0xFF);
        for (var y = box.Y; y < box.Bottom; y++)
        {
            var row = bgra.Slice(((y * width) + box.X) * 4, box.Width * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                row[x] = b;
                row[x + 1] = g;
                row[x + 2] = r;
                row[x + 3] = 0xFF;
            }
        }
    }
}
