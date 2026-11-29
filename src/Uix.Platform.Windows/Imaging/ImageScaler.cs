namespace Uix.Platform.Windows.Imaging;

/// <summary>
/// Downscaling of 32-bit BGRA pixels by area averaging (box filter): every target pixel is the mean of the source pixels it
/// covers. Colour-true (unlike GDI <c>HALFTONE</c>, which shifted solid colours), deterministic and platform-neutral.
/// </summary>
public static class ImageScaler
{
    /// <summary>Scales <paramref name="source"/> (top-down rows, <c>stride = 4 * width</c>) down to the target size.</summary>
    public static byte[] DownscaleBgra(ReadOnlySpan<byte> source, int width, int height, int targetWidth, int targetHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(targetWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetHeight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetWidth, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetHeight, height);
        if (source.Length < width * height * 4)
        {
            throw new ArgumentException("The pixel buffer is smaller than width and height require.", nameof(source));
        }

        // Source column range of every target column: [x0, x1), never empty.
        var columns = new int[targetWidth + 1];
        for (var x = 0; x <= targetWidth; x++)
        {
            columns[x] = (int)((long)x * width / targetWidth);
        }

        var target = new byte[targetWidth * targetHeight * 4];
        var sums = new long[targetWidth * 3];
        for (var ty = 0; ty < targetHeight; ty++)
        {
            var y0 = (int)((long)ty * height / targetHeight);
            var y1 = (int)((long)(ty + 1) * height / targetHeight);
            Array.Clear(sums);
            for (var y = y0; y < y1; y++)
            {
                var row = source.Slice(y * width * 4, width * 4);
                for (var tx = 0; tx < targetWidth; tx++)
                {
                    long b = 0, g = 0, r = 0;
                    for (var x = columns[tx]; x < columns[tx + 1]; x++)
                    {
                        b += row[x * 4];
                        g += row[(x * 4) + 1];
                        r += row[(x * 4) + 2];
                    }

                    sums[tx * 3] += b;
                    sums[(tx * 3) + 1] += g;
                    sums[(tx * 3) + 2] += r;
                }
            }

            var rows = y1 - y0;
            for (var tx = 0; tx < targetWidth; tx++)
            {
                long count = (long)rows * (columns[tx + 1] - columns[tx]);
                var o = ((ty * targetWidth) + tx) * 4;
                target[o] = (byte)((sums[tx * 3] + (count / 2)) / count);
                target[o + 1] = (byte)((sums[(tx * 3) + 1] + (count / 2)) / count);
                target[o + 2] = (byte)((sums[(tx * 3) + 2] + (count / 2)) / count);
                target[o + 3] = 255;
            }
        }

        return target;
    }
}
