using System.Diagnostics;
using System.Text;
using Uix.Platform.Windows.Capture;
using Uix.Platform.Windows.Imaging;
using Uix.Tests.Shared;

namespace Uix.Platform.Windows.Tests;

/// <summary>PNG encoder (S10) against an independent test decoder; no desktop needed.</summary>
public sealed class PngEncoderTests
{
    [Fact]
    public void Crc32_matches_the_standard_check_value() =>
        Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(17, 9)]
    [InlineData(64, 32)]
    [InlineData(200, 120)]
    public void Round_trip_preserves_every_pixel(int width, int height)
    {
        var random = new Random(width * 1000 + height);
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;

                // Gradients (Sub/Up/Paeth win), noise in one region (None/Average win) and a junk alpha byte.
                var noisy = x > width / 2 && y > height / 2;
                bgra[i] = noisy ? (byte)random.Next(256) : (byte)(x * 7);
                bgra[i + 1] = noisy ? (byte)random.Next(256) : (byte)(y * 5);
                bgra[i + 2] = (byte)((x + y) * 3);
                bgra[i + 3] = (byte)random.Next(256);
            }
        }

        var decoded = PngTestDecoder.Decode(PngEncoder.EncodeBgra(bgra, width, height, width * 4));

        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                Assert.Equal((bgra[i + 2], bgra[i + 1], bgra[i]), decoded.Pixel(x, y));
            }
        }
    }

    [Fact]
    public void Stride_padding_is_ignored()
    {
        // 2x2 image with 4 bytes of padding per row; the padding must not leak into the image.
        byte[] bgra =
        [
            1, 2, 3, 0, 4, 5, 6, 0, 0xEE, 0xEE, 0xEE, 0xEE,
            7, 8, 9, 0, 10, 11, 12, 0, 0xEE, 0xEE, 0xEE, 0xEE,
        ];
        var decoded = PngTestDecoder.Decode(PngEncoder.EncodeBgra(bgra, 2, 2, 12));
        Assert.Equal([3, 2, 1, 6, 5, 4, 9, 8, 7, 12, 11, 10], decoded.Rgb);
    }

    [Fact]
    public void Output_is_deterministic_and_compresses_flat_areas()
    {
        var bgra = Enumerable.Range(0, 400 * 300).SelectMany(_ => new byte[] { 40, 160, 220, 255 }).ToArray();
        var first = PngEncoder.EncodeBgra(bgra, 400, 300, 1600);
        var second = PngEncoder.EncodeBgra(bgra, 400, 300, 1600);
        Assert.Equal(first, second);
        Assert.True(first.Length < 4000, $"a flat 400x300 image should compress well, got {first.Length} bytes");
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PngEncoder.EncodeBgra(new byte[16], 0, 1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => PngEncoder.EncodeBgra(new byte[16], 2, 2, 4));
        Assert.Throws<ArgumentException>(() => PngEncoder.EncodeBgra(new byte[15], 2, 2, 8));
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Full_hd_encodes_within_the_budget()
    {
        // NFR (SPEC-PHASE2 §11): a full-HD capture incl. PNG ≤ 300 ms; the encoder must leave room for the capture itself (≤ 250 ms).
        // The budget is the encoder's own cost: one full-size warm-up (tiered JIT, OSR of the row loop, ZLib buffers), then the best of
        // three runs – under the parallel unit-test run a single wall-clock sample also measured the waits for a free core (S31
        // hardening; sequentially ~50 ms after vectorising the filters, before ~90 ms).
        var bgra = UiLikeFullHd();
        PngEncoder.EncodeBgra(bgra, 1920, 1080, 1920 * 4); // warm-up
        var best = long.MaxValue;
        byte[]? png = null;
        var samples = new List<long>();
        for (var run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            png = PngEncoder.EncodeBgra(bgra, 1920, 1080, 1920 * 4);
            watch.Stop();
            samples.Add(watch.ElapsedMilliseconds);
            best = Math.Min(best, watch.ElapsedMilliseconds);
        }

        Assert.Equal(1920, PngTestDecoder.Decode(png!).Width);
        Assert.True(best < 250, $"encoding full HD took {string.Join("/", samples)} ms (best {best} ms)");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(35)]
    [InlineData(48)]
    [InlineData(1920 * 3)]
    public void Vector_filters_match_the_scalar_reference(int length)
    {
        var random = new Random(length);
        for (var round = 0; round < 20; round++)
        {
            var row = new byte[length];
            var above = new byte[length];
            random.NextBytes(row);
            random.NextBytes(above);
            if (round % 4 == 0)
            {
                // Extremes: the 16-bit Paeth distances and the byte average must not overflow.
                for (var i = 0; i < length; i++)
                {
                    row[i] = (byte)(random.Next(2) * 255);
                    above[i] = (byte)(random.Next(2) * 255);
                }
            }

            var output = new byte[length];
            PngEncoder.FilterSub(row, output);
            Assert.Equal(Reference(row, above, (x, a, b, c) => x - a, useAbove: false), output);
            PngEncoder.FilterUp(row, above, output);
            Assert.Equal(Reference(row, above, (x, a, b, c) => x - b, useAbove: true), output);
            PngEncoder.FilterAverage(row, above, output);
            Assert.Equal(Reference(row, above, (x, a, b, c) => x - ((a + b) >> 1), useAbove: true), output);
            PngEncoder.FilterPaeth(row, above, output);
            Assert.Equal(Reference(row, above, (x, a, b, c) => x - ScalarPaeth(a, b, c), useAbove: true), output);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(128 * 16)]
    [InlineData((128 * 16) + 1)]
    [InlineData((1920 * 3) + 1)]
    [InlineData(100_000)]
    public void Vector_score_matches_the_scalar_sum_of_signed_magnitudes(int length)
    {
        var random = new Random(length);
        var data = new byte[length];
        random.NextBytes(data);
        Assert.Equal(data.Sum(v => v < 128 ? (long)v : 256 - v), PngEncoder.Score(data));

        Array.Fill(data, (byte)0x80); // the largest magnitude (128) in every lane
        Assert.Equal(128L * length, PngEncoder.Score(data));
    }

    /// <summary>The PNG filter formulas byte by byte (a = left, b = above, c = above-left; 0 outside the row or in the first row).</summary>
    private static byte[] Reference(byte[] row, byte[] above, Func<int, int, int, int, int> filter, bool useAbove)
    {
        var result = new byte[row.Length];
        for (var i = 0; i < row.Length; i++)
        {
            var a = i >= 3 ? row[i - 3] : 0;
            var b = useAbove ? above[i] : 0;
            var c = useAbove && i >= 3 ? above[i - 3] : 0;
            result[i] = (byte)filter(row[i], a, b, c);
        }

        return result;
    }

    private static int ScalarPaeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>UI-like content: mostly flat with some structure.</summary>
    private static byte[] UiLikeFullHd()
    {
        var random = new Random(7);
        var bgra = new byte[1920 * 1080 * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var v = (byte)((i / 4 % 1920) / 64 * 16);
            bgra[i] = v;
            bgra[i + 1] = (byte)(v ^ (random.Next(32) == 0 ? 0x55 : 0));
            bgra[i + 2] = 200;
        }

        return bgra;
    }

    [Theory]
    [InlineData(100, 50, null, 100, 50)]
    [InlineData(100, 50, 100, 100, 50)]
    [InlineData(100, 50, 200, 100, 50)]
    [InlineData(1000, 500, 100, 100, 50)]
    [InlineData(500, 1000, 100, 50, 100)]
    [InlineData(1001, 3, 16, 16, 1)]
    [InlineData(3, 3, 2, 2, 2)]
    public void Scaled_size_keeps_the_aspect_ratio_and_never_upscales(int width, int height, int? max, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), ScreenCapture.ScaledSize(width, height, max));
}
