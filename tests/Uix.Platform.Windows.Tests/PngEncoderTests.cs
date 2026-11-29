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
    public void Full_hd_encodes_within_the_budget()
    {
        // NFR (SPEC-PHASE2 §11): a full-HD capture incl. PNG ≤ 300 ms; the encoder must leave room for the capture itself.
        var random = new Random(7);
        var bgra = new byte[1920 * 1080 * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            // UI-like content: mostly flat with some structure.
            var v = (byte)((i / 4 % 1920) / 64 * 16);
            bgra[i] = v;
            bgra[i + 1] = (byte)(v ^ (random.Next(32) == 0 ? 0x55 : 0));
            bgra[i + 2] = 200;
        }

        PngEncoder.EncodeBgra(bgra, 64, 64, 1920 * 4); // warm-up (JIT)
        var watch = Stopwatch.StartNew();
        var png = PngEncoder.EncodeBgra(bgra, 1920, 1080, 1920 * 4);
        watch.Stop();
        Assert.Equal(1920, PngTestDecoder.Decode(png).Width);
        Assert.True(watch.ElapsedMilliseconds < 250, $"encoding full HD took {watch.ElapsedMilliseconds} ms");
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
