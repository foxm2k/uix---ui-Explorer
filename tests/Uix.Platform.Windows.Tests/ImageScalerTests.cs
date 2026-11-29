using Uix.Platform.Windows.Imaging;

namespace Uix.Platform.Windows.Tests;

/// <summary>Area-averaging downscaler of the screenshots (S10).</summary>
public sealed class ImageScalerTests
{
    [Fact]
    public void Solid_quadrants_keep_their_exact_colours()
    {
        // 64x32 with four solid quadrants, scaled to 16x8: every target pixel lies inside one quadrant.
        var source = new byte[64 * 32 * 4];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var (r, g, b) = (x < 32, y < 16) switch
                {
                    (true, true) => (0xDC, 0x28, 0x28),
                    (false, true) => (0x28, 0xA0, 0x3C),
                    (true, false) => (0x1E, 0x5A, 0xDC),
                    _ => (0xF0, 0xC8, 0x1E),
                };
                var i = ((y * 64) + x) * 4;
                (source[i], source[i + 1], source[i + 2]) = ((byte)b, (byte)g, (byte)r);
            }
        }

        var target = ImageScaler.DownscaleBgra(source, 64, 32, 16, 8);
        Assert.Equal(16 * 8 * 4, target.Length);
        Assert.Equal((0x28, 0x28, 0xDC), Bgr(target, 16, 3, 1));
        Assert.Equal((0x3C, 0xA0, 0x28), Bgr(target, 16, 12, 1));
        Assert.Equal((0xDC, 0x5A, 0x1E), Bgr(target, 16, 3, 6));
        Assert.Equal((0x1E, 0xC8, 0xF0), Bgr(target, 16, 12, 6));
    }

    [Fact]
    public void Each_target_pixel_is_the_rounded_mean_of_its_area()
    {
        // 3x1 → 1x1: mean of 0, 10 and 21 (rounded) = 10; uneven split 5x1 → 2x1 covers [0,2) and [2,5).
        byte[] three = [0, 0, 0, 0, 10, 10, 10, 0, 21, 21, 21, 0];
        Assert.Equal(10, ImageScaler.DownscaleBgra(three, 3, 1, 1, 1)[0]);

        byte[] five = [0, 0, 0, 0, 2, 2, 2, 0, 30, 30, 30, 0, 30, 30, 30, 0, 33, 33, 33, 0];
        var two = ImageScaler.DownscaleBgra(five, 5, 1, 2, 1);
        Assert.Equal(1, two[0]);
        Assert.Equal(31, two[4]);
        Assert.Equal(255, two[3]);
    }

    [Fact]
    public void Upscaling_and_short_buffers_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageScaler.DownscaleBgra(new byte[16], 2, 2, 3, 2));
        Assert.Throws<ArgumentException>(() => ImageScaler.DownscaleBgra(new byte[15], 2, 2, 1, 1));
    }

    private static (int B, int G, int R) Bgr(byte[] bgra, int width, int x, int y)
    {
        var i = ((y * width) + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2]);
    }
}
