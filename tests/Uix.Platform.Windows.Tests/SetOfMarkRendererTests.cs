using Uix.Platform.Windows.Imaging;

namespace Uix.Platform.Windows.Tests;

/// <summary>Bitmap digits and Set-of-Mark drawing (SPEC-PHASE5 §5.4, D11, AK-V2), pixel by pixel.</summary>
public sealed class SetOfMarkRendererTests
{
    private const uint Background = 0xC8C8C8;

    private static byte[] Canvas(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 0xC8;
            pixels[i + 3] = 0xFF;
        }

        return pixels;
    }

    private static uint At(byte[] bgra, int width, int x, int y)
    {
        var o = ((y * width) + x) * 4;
        return ((uint)bgra[o + 2] << 16) | ((uint)bgra[o + 1] << 8) | bgra[o];
    }

    [Fact]
    public void Every_digit_has_a_distinct_glyph()
    {
        var glyphs = Enumerable.Range(0, 10).Select(d => string.Concat(
            Enumerable.Range(0, DigitFont.GlyphHeight * DigitFont.GlyphWidth)
                .Select(i => DigitFont.IsSet((char)('0' + d), i % DigitFont.GlyphWidth, i / DigitFont.GlyphWidth) ? '#' : '.'))).ToArray();

        Assert.Equal(10, glyphs.Distinct().Count());
        Assert.All(glyphs, g => Assert.Contains('#', g));
        Assert.False(DigitFont.IsSet('1', -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DigitFont.IsSet('a', 0, 0));
        Assert.Equal((11, 7), DigitFont.Measure("42", 1));
        Assert.Equal((22, 14), DigitFont.Measure("42", 2));
    }

    [Fact]
    public void A_frame_is_two_pixels_wide_in_the_first_palette_colour_and_leaves_the_inside_alone()
    {
        const int w = 200, h = 150;
        var pixels = Canvas(w, h);
        var placed = SetOfMarkRenderer.Draw(pixels, w, h, [new SetOfMark(7, new ImageBox(40, 50, 100, 60))], glyphScale: 1);

        var color = SetOfMarkRenderer.Palette[0];
        Assert.Equal(color, placed[0].ColorRgb);
        foreach (var (x, y) in new[] { (40, 80), (41, 80), (138, 80), (139, 80), (90, 108), (90, 109) })
        {
            Assert.Equal(color, At(pixels, w, x, y));
        }

        foreach (var (x, y) in new[] { (42, 80), (137, 80), (39, 80), (140, 80), (90, 107), (90, 110), (90, 80) })
        {
            Assert.Equal(Background, At(pixels, w, x, y));
        }
    }

    [Fact]
    public void The_label_shows_the_number_in_white_digits_with_a_dark_outline_above_the_frame()
    {
        const int w = 200, h = 150;
        var pixels = Canvas(w, h);
        var placed = SetOfMarkRenderer.Draw(pixels, w, h, [new SetOfMark(42, new ImageBox(40, 50, 100, 60))], glyphScale: 1);

        var (lw, lh) = SetOfMarkRenderer.LabelSize(42, 1);
        Assert.Equal((11 + 4, 7 + 4), (lw, lh));
        var label = placed[0].LabelBox;
        Assert.Equal(new ImageBox(40, 50 - lh, lw, lh), label); // outside, above the top-left corner

        var padding = SetOfMarkRenderer.PaddingFor(1);
        var text = "42";
        for (var i = 0; i < text.Length; i++)
        {
            for (var gy = 0; gy < DigitFont.GlyphHeight; gy++)
            {
                for (var gx = 0; gx < DigitFont.GlyphWidth; gx++)
                {
                    var x = label.X + padding + (i * 6) + gx;
                    var y = label.Y + padding + gy;
                    var expected = DigitFont.IsSet(text[i], gx, gy) ? SetOfMarkRenderer.DigitRgb : (uint?)null;
                    var actual = At(pixels, w, x, y);
                    if (expected is { } white)
                    {
                        Assert.Equal(white, actual);
                    }
                    else
                    {
                        Assert.NotEqual(SetOfMarkRenderer.DigitRgb, actual);
                    }
                }
            }
        }

        // Corner of the label box: the fill colour; next to a set pixel of the "4": the outline.
        Assert.Equal(SetOfMarkRenderer.Palette[0], At(pixels, w, label.X, label.Y));
        Assert.Equal(SetOfMarkRenderer.OutlineRgb, At(pixels, w, label.X + padding + 3 - 1, label.Y + padding));
    }

    [Fact]
    public void Labels_never_overlap_and_fall_back_inside_at_the_image_edge()
    {
        const int w = 300, h = 200;
        var pixels = Canvas(w, h);
        SetOfMark[] marks =
        [
            new(1, new ImageBox(0, 0, 120, 40)),     // at the top edge: no room above → inside
            new(2, new ImageBox(0, 0, 60, 20)),      // same corner: must move elsewhere
            new(103, new ImageBox(150, 100, 80, 50)),
            new(104, new ImageBox(150, 100, 80, 50)),
            new(5, new ImageBox(-40, 180, 100, 60)), // partly outside the image: clipped
        ];

        var placed = SetOfMarkRenderer.Draw(pixels, w, h, marks, glyphScale: 1);

        Assert.Equal(5, placed.Count);
        Assert.Equal(new ImageBox(0, 0, 60, 20).X, placed[0].LabelBox.X);
        Assert.Equal(0, placed[0].LabelBox.Y);
        Assert.All(placed, p => Assert.True(p.LabelBox.Inside(w, h), p.ToString()));
        for (var i = 0; i < placed.Count; i++)
        {
            for (var j = i + 1; j < placed.Count; j++)
            {
                Assert.False(placed[i].LabelBox.Intersects(placed[j].LabelBox), $"{placed[i].LabelBox} / {placed[j].LabelBox}");
            }
        }

        Assert.Equal(new ImageBox(0, 180, 60, 20), placed[4].Frame);
        Assert.Equal(SetOfMarkRenderer.Palette[4], placed[4].ColorRgb);
    }

    [Fact]
    public void Large_images_use_double_size_digits_and_drawing_is_deterministic()
    {
        Assert.Equal(1, SetOfMarkRenderer.GlyphScaleFor(599, 300));
        Assert.Equal(2, SetOfMarkRenderer.GlyphScaleFor(600, 300));

        const int w = 800, h = 600;
        var first = Canvas(w, h);
        var second = Canvas(w, h);
        SetOfMark[] marks = [new(12, new ImageBox(100, 100, 200, 50)), new(345, new ImageBox(400, 300, 30, 30))];
        var placed = SetOfMarkRenderer.Draw(first, w, h, marks);
        SetOfMarkRenderer.Draw(second, w, h, marks);

        Assert.Equal(first, second);
        Assert.Equal(SetOfMarkRenderer.LabelSize(12, 2), (placed[0].LabelBox.Width, placed[0].LabelBox.Height));
        Assert.Equal((22 + 6, 14 + 6), SetOfMarkRenderer.LabelSize(12, 2));
    }

    [Fact]
    public void Marks_outside_the_image_are_skipped()
    {
        var pixels = Canvas(50, 50);
        var placed = SetOfMarkRenderer.Draw(pixels, 50, 50, [new SetOfMark(1, new ImageBox(60, 60, 10, 10))]);
        Assert.Empty(placed);
        Assert.All(Enumerable.Range(0, 50 * 50), i => Assert.Equal(Background, At(pixels, 50, i % 50, i / 50)));
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Two_hundred_marks_on_a_full_hd_image_take_a_few_milliseconds()
    {
        // NFR (SPEC-PHASE5 §8): the marks are a small part of the 400 ms of an annotated Full HD screenshot.
        var pixels = Canvas(1920, 1080);
        var marks = Enumerable.Range(0, 200)
            .Select(i => new SetOfMark(1000 + i, new ImageBox((i % 20) * 95, (i / 20) * 105, 80, 90)))
            .ToArray();
        SetOfMarkRenderer.Draw(pixels, 1920, 1080, marks); // warm-up (JIT)

        // Best of three (sequentially ~7 ms): under the parallel unit-test run a single wall-clock sample also measured the waits for a
        // free core (S31 hardening); the budget itself is unchanged.
        var samples = new List<long>();
        IReadOnlyList<PlacedMark>? placed = null;
        for (var run = 0; run < 3; run++)
        {
            var canvas = Canvas(1920, 1080);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            placed = SetOfMarkRenderer.Draw(canvas, 1920, 1080, marks);
            watch.Stop();
            samples.Add(watch.ElapsedMilliseconds);
        }

        Assert.Equal(200, placed!.Count);
        Assert.True(samples.Min() < 50, $"{string.Join("/", samples)} ms");
    }
}
