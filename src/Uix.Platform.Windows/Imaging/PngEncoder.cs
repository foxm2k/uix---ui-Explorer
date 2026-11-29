using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;

namespace Uix.Platform.Windows.Imaging;

/// <summary>
/// Minimal PNG encoder for screenshots (SPEC-PHASE2 §3.1): 8-bit RGB without alpha (colour type 2), one adaptive filter per
/// row (the usual "minimum sum of absolute differences" heuristic), zlib via <see cref="ZLibStream"/> and an own CRC-32.
/// Pure managed code without Windows or COM dependencies, deterministic for a given input.
/// </summary>
public static class PngEncoder
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private const int BytesPerPixel = 3;

    /// <summary>Encodes 32-bit BGRA pixels (top-down rows, alpha ignored) as a PNG file.</summary>
    /// <param name="stride">Bytes per source row (at least <c>4 * width</c>).</param>
    public static byte[] EncodeBgra(ReadOnlySpan<byte> bgra, int width, int height, int stride, CompressionLevel level = CompressionLevel.Optimal)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, width * 4);
        if (bgra.Length < ((long)stride * (height - 1)) + (width * 4))
        {
            throw new ArgumentException("The pixel buffer is smaller than width, height and stride require.", nameof(bgra));
        }

        var rowBytes = width * BytesPerPixel;
        var previous = new byte[rowBytes];
        var current = new byte[rowBytes];
        var filtered = new byte[5][];
        for (var f = 0; f < filtered.Length; f++)
        {
            filtered[f] = new byte[rowBytes + 1];
            filtered[f][0] = (byte)f;
        }

        using var idat = new MemoryStream();
        using (var zlib = new ZLibStream(idat, level, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                var source = bgra.Slice(y * stride, width * 4);
                for (int x = 0, s = 0, d = 0; x < width; x++, s += 4, d += 3)
                {
                    current[d] = source[s + 2];
                    current[d + 1] = source[s + 1];
                    current[d + 2] = source[s];
                }

                zlib.Write(FilterRow(current, y == 0 ? null : previous, filtered));
                (previous, current) = (current, previous);
            }
        }

        using var png = new MemoryStream((int)Math.Min(int.MaxValue, idat.Length + 128));
        png.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 2; // colour type: truecolour (RGB)
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // no interlace
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, idat.GetBuffer().AsSpan(0, (int)idat.Length));
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>Returns the filtered row (filter type byte first) with the smallest sum of absolute values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static byte[] FilterRow(byte[] row, byte[]? above, byte[][] candidates)
    {
        // One tight loop per filter (no per-byte dispatch): this runs for every pixel of every capture.
        var n = row.Length;
        var none = candidates[0];
        var sub = candidates[1];
        var up = candidates[2];
        var average = candidates[3];
        var paeth = candidates[4];
        Buffer.BlockCopy(row, 0, none, 1, n);
        for (var i = 0; i < n; i++)
        {
            var a = i >= BytesPerPixel ? row[i - BytesPerPixel] : 0;
            sub[i + 1] = (byte)(row[i] - a);
        }

        if (above is null)
        {
            // First row: b = c = 0, so Up = None, Average = x - a/2 and Paeth = Sub.
            Buffer.BlockCopy(row, 0, up, 1, n);
            for (var i = 0; i < n; i++)
            {
                var a = i >= BytesPerPixel ? row[i - BytesPerPixel] : 0;
                average[i + 1] = (byte)(row[i] - (a >> 1));
            }

            Buffer.BlockCopy(sub, 1, paeth, 1, n);
        }
        else
        {
            for (var i = 0; i < n; i++)
            {
                up[i + 1] = (byte)(row[i] - above[i]);
            }

            for (var i = 0; i < n; i++)
            {
                int a = i >= BytesPerPixel ? row[i - BytesPerPixel] : 0;
                int b = above[i];
                int c = i >= BytesPerPixel ? above[i - BytesPerPixel] : 0;
                average[i + 1] = (byte)(row[i] - ((a + b) >> 1));
                paeth[i + 1] = (byte)(row[i] - Paeth(a, b, c));
            }
        }

        var best = 0;
        var bestScore = long.MaxValue;
        for (var filter = 0; filter < candidates.Length; filter++)
        {
            var score = Score(candidates[filter].AsSpan(1));
            if (score < bestScore)
            {
                bestScore = score;
                best = filter;
            }
        }

        return candidates[best];
    }

    /// <summary>Sum of the bytes read as signed values (|v| for v in -128..127).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static long Score(ReadOnlySpan<byte> filtered)
    {
        long score = 0;
        foreach (var value in filtered)
        {
            score += value < 128 ? value : 256 - value;
        }

        return score;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(type);
        output.Write(data);
        var crc = Crc32.Update(Crc32.Update(Crc32.Initial, type), data) ^ Crc32.Initial;
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        output.Write(word);
    }
}

/// <summary>CRC-32 (IEEE 802.3, reflected polynomial 0xEDB88320) as used by PNG and zlib.</summary>
public static class Crc32
{
    public const uint Initial = 0xFFFFFFFF;

    private static readonly uint[] Table = CreateTable();

    /// <summary>Continues a running CRC (start with <see cref="Initial"/>, finish with <c>^ Initial</c>).</summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>CRC-32 of <paramref name="data"/>.</summary>
    public static uint Compute(ReadOnlySpan<byte> data) => Update(Initial, data) ^ Initial;

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
