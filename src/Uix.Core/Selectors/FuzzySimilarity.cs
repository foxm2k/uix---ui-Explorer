using System.Runtime.CompilerServices;
using System.Text;

namespace Uix.Core.Selectors;

/// <summary>
/// Similarity of the fuzzy operator <c>~=</c> (SPEC-PHASE2 §4.2): <c>s = 1 − d / max(|a|, |b|)</c> with <c>d</c> the
/// optimal-string-alignment (restricted Damerau-Levenshtein) distance over Unicode code points of the normalised values
/// (NFC, trimmed, inner whitespace runs collapsed to one space, with <c> i</c> lower-cased per code point). Two empty
/// values have similarity 1. Matching is banded (Ukkonen): only distances up to <c>k = ⌊(1 − t) · max(|a|, |b|)⌋</c> are
/// computed, and when both values are longer than <see cref="MaxCodePoints"/> only equality counts.
/// </summary>
public static class FuzzySimilarity
{
    /// <summary>Threshold of <c>~=</c> without an explicit one.</summary>
    public const double DefaultThreshold = 0.8;

    /// <summary>Above this length (code points, after normalisation) on both sides only equality counts.</summary>
    public const int MaxCodePoints = 1024;

    /// <summary>Code points of <paramref name="value"/> after NFC, whitespace normalisation and optional case folding.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int[] Normalize(string value, bool caseInsensitive)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!BelowCombiningMarks(value) && !IsNormalizedSafe(value))
        {
            try
            {
                value = value.Normalize(NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                // Lone surrogates cannot be normalised: replace them by U+FFFD (as below), then normalise the rest.
                value = ReplaceLoneSurrogates(value).Normalize(NormalizationForm.FormC);
            }
        }

        // A string never has more code points than UTF-16 units.
        var result = new int[value.Length];
        var count = 0;
        var pendingSpace = false;
        for (var i = 0; i < value.Length; i++)
        {
            int codePoint = value[i];
            if (codePoint < 0x80)
            {
                if (char.IsWhiteSpace((char)codePoint))
                {
                    pendingSpace = count > 0;
                    continue;
                }

                if (caseInsensitive && codePoint is >= 'A' and <= 'Z')
                {
                    codePoint += 'a' - 'A';
                }
            }
            else
            {
                if (Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar; // lone surrogate
                    consumed = 1;
                }

                i += consumed - 1;
                if (Rune.IsWhiteSpace(rune))
                {
                    pendingSpace = count > 0;
                    continue;
                }

                codePoint = (caseInsensitive ? Rune.ToLowerInvariant(rune) : rune).Value;
            }

            if (pendingSpace)
            {
                result[count++] = ' ';
                pendingSpace = false;
            }

            result[count++] = codePoint;
        }

        return count == result.Length ? result : result[..count];
    }

    /// <summary>
    /// Every character below U+0300 (where combining marks start): such text is always in NFC, so the (comparatively
    /// expensive) normalisation check can be skipped. This covers ASCII and the Latin-1/Latin Extended letters (umlauts).
    /// </summary>
    private static bool BelowCombiningMarks(string value)
    {
        foreach (var c in value)
        {
            if (c >= (char)0x0300)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The similarity score of two values (full computation, no cutoff; for diagnostics and tests).</summary>
    public static double Score(string a, string b, bool caseInsensitive = false)
    {
        var x = Normalize(a, caseInsensitive);
        var y = Normalize(b, caseInsensitive);
        var longer = Math.Max(x.Length, y.Length);
        return longer == 0 ? 1.0 : 1.0 - (double)Distance(x, y, longer) / longer;
    }

    /// <summary>Whether the normalised values <paramref name="a"/> and <paramref name="b"/> have a score of at least <paramref name="threshold"/>.</summary>
    public static bool IsMatch(int[] a, int[] b, double threshold)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length > MaxCodePoints && b.Length > MaxCodePoints)
        {
            return a.AsSpan().SequenceEqual(b);
        }

        var longer = Math.Max(a.Length, b.Length);
        var k = MaxDistance(threshold, longer);
        return k >= 0 && Math.Abs(a.Length - b.Length) <= k && CountsAllow(a, b, k) && Distance(a, b, k) <= k;
    }

    /// <summary>
    /// Cheap lower bound before the band: every edit changes the multiset of code points by at most one element on each
    /// side (a transposition not at all), so <c>d ≥ max(|A − B|, |B − A|)</c>. Code points are counted in 64 buckets,
    /// which can only lower the bound, so it stays valid. Rejects most unrelated values in O(|a| + |b|).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool CountsAllow(int[] a, int[] b, int maxDistance)
    {
        var counts = t_counts ??= new int[64];
        Array.Clear(counts);
        foreach (var c in a)
        {
            counts[c & 63]++;
        }

        foreach (var c in b)
        {
            counts[c & 63]--;
        }

        int surplus = 0, deficit = 0;
        foreach (var count in counts)
        {
            if (count > 0)
            {
                surplus += count;
            }
            else
            {
                deficit -= count;
            }
        }

        return surplus <= maxDistance && deficit <= maxDistance;
    }

    /// <summary>
    /// <c>⌊(1 − t) · length⌋</c>, computed in decimal so that e.g. <c>(1 − 0.8) · 10</c> is exactly 2 (in double it is
    /// 1.999…, which would reject a score of exactly 0.8). Negative if nothing can match (<c>t</c> &gt; 1).
    /// </summary>
    internal static int MaxDistance(double threshold, int length)
    {
        if (double.IsNaN(threshold))
        {
            return -1;
        }

        var allowed = (1m - (decimal)Math.Clamp(threshold, 0, 2)) * length;
        return allowed < 0 ? -1 : (int)Math.Floor(allowed);
    }

    /// <summary>
    /// OSA distance of <paramref name="a"/> and <paramref name="b"/> if it is at most <paramref name="maxDistance"/>,
    /// otherwise <c>maxDistance + 1</c>. Only the diagonal band <c>|i − j| ≤ maxDistance</c> is computed, and the
    /// computation stops as soon as a whole row exceeds the bound (every alignment path crosses each row, and a
    /// transposition from row <c>i − 2</c> costs at least as much as the substitution path through row <c>i − 1</c>).
    /// </summary>
    /// <remarks>
    /// Tuned for the hot path (it runs for every candidate of a search): plain arrays, no <c>Math.Min</c> calls, one
    /// reused buffer per thread. Three rows of the matrix live in that buffer at rotating offsets.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int Distance(int[] a, int[] b, int maxDistance)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        var over = maxDistance + 1;
        if (Math.Abs(a.Length - b.Length) > maxDistance)
        {
            return over;
        }

        if (a.Length == 0 || b.Length == 0)
        {
            return Math.Max(a.Length, b.Length); // ≤ maxDistance, checked above
        }

        var m = b.Length;
        var width = m + 1;
        var rows = t_rows is { } cached && cached.Length >= 3 * width ? cached : t_rows = new int[Math.Max(3 * width, 256)];
        int beforePrevious = 0, previous = width, current = 2 * width;

        for (var j = 0; j <= m; j++)
        {
            rows[previous + j] = j <= maxDistance ? j : over;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            var low = i - maxDistance > 1 ? i - maxDistance : 1;
            var high = i + maxDistance < m ? i + maxDistance : m;
            rows[current] = i <= maxDistance ? i : over;
            if (low > 1)
            {
                rows[current + low - 1] = over; // left edge of the band
            }

            var rowMin = low == 1 ? rows[current] : over;
            var left = rows[current + low - 1];
            var ai = a[i - 1];
            var aBefore = i > 1 ? a[i - 2] : -1;
            for (var j = low; j <= high; j++)
            {
                var bj = b[j - 1];
                var value = rows[previous + j] + 1;           // deletion
                if (left + 1 < value)
                {
                    value = left + 1;                         // insertion
                }

                var diagonal = rows[previous + j - 1] + (ai == bj ? 0 : 1);
                if (diagonal < value)
                {
                    value = diagonal;                         // match or substitution
                }

                if (j > 1 && ai == b[j - 2] && aBefore == bj)
                {
                    var transposition = rows[beforePrevious + j - 2] + 1;
                    if (transposition < value)
                    {
                        value = transposition;
                    }
                }

                if (value > over)
                {
                    value = over;
                }

                rows[current + j] = value;
                left = value;
                if (value < rowMin)
                {
                    rowMin = value;
                }
            }

            if (high < m)
            {
                rows[current + high + 1] = over; // right edge: the next row reads it as "above"
            }

            if (rowMin > maxDistance)
            {
                return over;
            }

            (beforePrevious, previous, current) = (previous, current, beforePrevious);
        }

        var result = rows[previous + m];
        return result < over ? result : over;
    }

    [ThreadStatic]
    private static int[]? t_rows;

    [ThreadStatic]
    private static int[]? t_counts;

    private static string ReplaceLoneSurrogates(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                result.Append(c).Append(value[++i]);
            }
            else
            {
                result.Append(char.IsSurrogate(c) ? (char)0xFFFD : c);
            }
        }

        return result.ToString();
    }

    private static bool IsNormalizedSafe(string value)
    {
        try
        {
            return value.IsNormalized(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
