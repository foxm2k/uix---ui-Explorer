using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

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
    /// <remarks>
    /// The hot methods are fully optimised on their first call (<see cref="MethodImplOptions.AggressiveOptimization"/>): the daemon
    /// encodes rarely, and tier-0 code (vector intrinsics not expanded, loops waiting for OSR) made the first captures twice as slow.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
    /// <remarks>
    /// One tight, vectorised loop per filter (no per-byte dispatch): this runs for every pixel of every capture and was most of the
    /// encoder's time before (S31 hardening: ~55 of ~90 ms for full HD). The vector paths compute exactly the scalar formulas, so the
    /// output is byte-identical (<c>PngEncoderTests.Vector_filters_match_the_scalar_reference</c>); the first
    /// <see cref="BytesPerPixel"/> bytes and the tail of each row stay scalar.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static byte[] FilterRow(byte[] row, byte[]? above, byte[][] candidates)
    {
        var n = row.Length;
        var none = candidates[0];
        var sub = candidates[1];
        var up = candidates[2];
        var average = candidates[3];
        var paeth = candidates[4];
        Buffer.BlockCopy(row, 0, none, 1, n);
        FilterSub(row, sub.AsSpan(1, n));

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
            FilterUp(row, above, up.AsSpan(1, n));
            FilterAverage(row, above, average.AsSpan(1, n));
            FilterPaeth(row, above, paeth.AsSpan(1, n));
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

    /// <summary>Sub: <c>x - a</c> (a = the byte one pixel to the left, 0 in the first pixel).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void FilterSub(ReadOnlySpan<byte> row, Span<byte> output)
    {
        var n = row.Length;
        var i = 0;
        for (; i < Math.Min(BytesPerPixel, n); i++)
        {
            output[i] = row[i];
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + Vector128<byte>.Count <= n; i += Vector128<byte>.Count)
            {
                (Vector128.Create(row.Slice(i, Vector128<byte>.Count)) - Vector128.Create(row.Slice(i - BytesPerPixel, Vector128<byte>.Count)))
                    .CopyTo(output[i..]);
            }
        }

        for (; i < n; i++)
        {
            output[i] = (byte)(row[i] - row[i - BytesPerPixel]);
        }
    }

    /// <summary>Up: <c>x - b</c> (b = the byte above).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void FilterUp(ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> output)
    {
        var n = row.Length;
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + Vector128<byte>.Count <= n; i += Vector128<byte>.Count)
            {
                (Vector128.Create(row.Slice(i, Vector128<byte>.Count)) - Vector128.Create(above.Slice(i, Vector128<byte>.Count))).CopyTo(output[i..]);
            }
        }

        for (; i < n; i++)
        {
            output[i] = (byte)(row[i] - above[i]);
        }
    }

    /// <summary>Average: <c>x - ⌊(a + b) / 2⌋</c>; in bytes without widening as <c>(a &amp; b) + ((a ^ b) &gt;&gt; 1)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void FilterAverage(ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> output)
    {
        var n = row.Length;
        var i = 0;
        for (; i < Math.Min(BytesPerPixel, n); i++)
        {
            output[i] = (byte)(row[i] - (above[i] >> 1));
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + Vector128<byte>.Count <= n; i += Vector128<byte>.Count)
            {
                var a = Vector128.Create(row.Slice(i - BytesPerPixel, Vector128<byte>.Count));
                var b = Vector128.Create(above.Slice(i, Vector128<byte>.Count));
                var floorAverage = (a & b) + Vector128.ShiftRightLogical(a ^ b, 1);
                (Vector128.Create(row.Slice(i, Vector128<byte>.Count)) - floorAverage).CopyTo(output[i..]);
            }
        }

        for (; i < n; i++)
        {
            output[i] = (byte)(row[i] - ((row[i - BytesPerPixel] + above[i]) >> 1));
        }
    }

    /// <summary>Paeth: <c>x - Paeth(a, b, c)</c> (c = the byte above-left); the vector path compares in 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void FilterPaeth(ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> output)
    {
        var n = row.Length;
        var i = 0;
        for (; i < Math.Min(BytesPerPixel, n); i++)
        {
            output[i] = (byte)(row[i] - Paeth(0, above[i], 0));
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + Vector128<byte>.Count <= n; i += Vector128<byte>.Count)
            {
                var (aLow, aHigh) = Vector128.Widen(Vector128.Create(row.Slice(i - BytesPerPixel, Vector128<byte>.Count)));
                var (bLow, bHigh) = Vector128.Widen(Vector128.Create(above.Slice(i, Vector128<byte>.Count)));
                var (cLow, cHigh) = Vector128.Widen(Vector128.Create(above.Slice(i - BytesPerPixel, Vector128<byte>.Count)));
                var predictor = Vector128.Narrow(
                    PaethPredictor(aLow.AsInt16(), bLow.AsInt16(), cLow.AsInt16()).AsUInt16(),
                    PaethPredictor(aHigh.AsInt16(), bHigh.AsInt16(), cHigh.AsInt16()).AsUInt16());
                (Vector128.Create(row.Slice(i, Vector128<byte>.Count)) - predictor).CopyTo(output[i..]);
            }
        }

        for (; i < n; i++)
        {
            output[i] = (byte)(row[i] - Paeth(row[i - BytesPerPixel], above[i], above[i - BytesPerPixel]));
        }
    }

    /// <summary><see cref="Paeth"/> for eight values at once (p - a = b - c, p - b = a - c, p - c = (b - c) + (a - c)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> PaethPredictor(Vector128<short> a, Vector128<short> b, Vector128<short> c)
    {
        var pa = Vector128.Abs(b - c);
        var pb = Vector128.Abs(a - c);
        var pc = Vector128.Abs(b - c + a - c);
        var takeA = Vector128.LessThanOrEqual(pa, pb) & Vector128.LessThanOrEqual(pa, pc);
        var takeB = Vector128.LessThanOrEqual(pb, pc);
        return Vector128.ConditionalSelect(takeA, a, Vector128.ConditionalSelect(takeB, b, c));
    }

    /// <summary>Sum of the bytes read as signed values (|v| for v in -128..127).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static long Score(ReadOnlySpan<byte> filtered)
    {
        long score = 0;
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // |v| of an sbyte is at most 128 (Abs(-128) stays 0x80 = 128 read unsigned); two widened halves add ≤ 256 per 16-bit lane
            // and round, so the lanes are flushed every 128 rounds (≤ 32768) long before they could overflow.
            const int RoundsPerFlush = 128;
            var lanes = Vector128<ushort>.Zero;
            var rounds = 0;
            for (; i + Vector128<byte>.Count <= filtered.Length; i += Vector128<byte>.Count)
            {
                var magnitude = Vector128.Abs(Vector128.Create(filtered.Slice(i, Vector128<byte>.Count)).AsSByte()).AsByte();
                var (low, high) = Vector128.Widen(magnitude);
                lanes += low + high;
                if (++rounds == RoundsPerFlush)
                {
                    score += Flush(lanes);
                    lanes = Vector128<ushort>.Zero;
                    rounds = 0;
                }
            }

            score += Flush(lanes);
        }

        for (; i < filtered.Length; i++)
        {
            var value = filtered[i];
            score += value < 128 ? value : 256 - value;
        }

        return score;

        static long Flush(Vector128<ushort> lanes)
        {
            var (low, high) = Vector128.Widen(lanes);
            return Vector128.Sum(low + high);
        }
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
