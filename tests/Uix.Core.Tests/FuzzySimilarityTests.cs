using System.Diagnostics;
using Uix.Core.Selectors;

namespace Uix.Core.Tests;

/// <summary>Similarity score of <c>~=</c> (SPEC-PHASE2 §4.2): OSA distance over normalised code points, banded with cutoff.</summary>
public class FuzzySimilarityTests
{
    private static int[] N(string value, bool caseInsensitive = false) => FuzzySimilarity.Normalize(value, caseInsensitive);

    [Theory]
    [InlineData("Speichern", "Speichern", 1.0)]
    [InlineData("Speichern", "Speichen", 1 - 1 / 9.0)] // deletion
    [InlineData("Speichern", "Speichernn", 1 - 1 / 10.0)] // insertion
    [InlineData("Speichern", "Speicharn", 1 - 1 / 9.0)] // substitution
    [InlineData("Speichern", "Speicehrn", 1 - 1 / 9.0)] // adjacent transposition counts once
    [InlineData("", "", 1.0)]
    [InlineData("", "a", 0.0)]
    [InlineData("abc", "xyz", 0.0)]
    public void Score_is_one_minus_distance_over_the_longer_length(string a, string b, double expected) =>
        Assert.Equal(expected, FuzzySimilarity.Score(a, b), 1e-12);

    [Fact]
    public void Distance_is_the_optimal_string_alignment_not_the_unrestricted_Damerau_distance()
    {
        // Unrestricted Damerau-Levenshtein gives 2 (CA → AC → ABC); OSA may not edit a transposed pair again.
        Assert.Equal(3, FuzzySimilarity.Distance(N("CA"), N("ABC"), 10));
        Assert.Equal(1, FuzzySimilarity.Distance(N("ab"), N("ba"), 10));
    }

    [Fact]
    public void Values_are_compared_by_code_points()
    {
        // 😀 is two UTF-16 units but one code point: one substitution out of three code points.
        Assert.Equal(1 - 1 / 3.0, FuzzySimilarity.Score("a😀b", "a😀c"), 1e-12);
        Assert.Equal(1 - 1 / 3.0, FuzzySimilarity.Score("a😀b", "a😃b"), 1e-12);
        Assert.Equal(3, N("a😀b").Length);
    }

    [Fact]
    public void Both_sides_are_NFC_normalised_but_accents_are_kept()
    {
        Assert.Equal(1.0, FuzzySimilarity.Score("\u00DCbernehmen", "U\u0308bernehmen"));
        Assert.Equal(1 - 1 / 7.0, FuzzySimilarity.Score("Löschen", "Loschen"), 1e-12);
    }

    [Theory]
    [InlineData("  Click   me ", "Click me")]
    [InlineData("Click\tme", "Click me")]
    [InlineData("\r\nClick\r\n \u00A0me\n", "Click me")]
    public void Whitespace_is_trimmed_and_collapsed(string a, string b) => Assert.Equal(1.0, FuzzySimilarity.Score(a, b));

    [Fact]
    public void Case_flag_lower_cases_every_code_point_invariantly()
    {
        Assert.Equal(1.0, FuzzySimilarity.Score("RECHNUNGEN", "rechnungen", caseInsensitive: true));
        Assert.Equal(1.0, FuzzySimilarity.Score("ÜBERNEHMEN", "übernehmen", caseInsensitive: true));
        Assert.True(FuzzySimilarity.Score("RECHNUNGEN", "rechnungen") < 0.2);
    }

    [Fact]
    public void Lone_surrogates_do_not_throw()
    {
        Assert.Equal(1.0, FuzzySimilarity.Score("a\ud800b", "a\ud800b"));
        Assert.True(FuzzySimilarity.Score("a\ud800b", "axb") < 1.0);

        // Review S11: a lone surrogate must not switch off NFC for the rest of the value.
        Assert.Equal(1.0, FuzzySimilarity.Score("e\u0301\ud800", "\u00E9\ud800"));
    }

    [Theory]
    [InlineData("abcdefghij", "abcdefghXY", 0.8, true)] // s = 0.8 exactly: (1 − 0.8) · 10 must not round down to 1
    [InlineData("abcdefghij", "abcdefgXYZ", 0.8, false)]
    [InlineData("abcdefghij", "abcdefghij", 1.0, true)]
    [InlineData("abcdefghij", "abcdefghiX", 1.0, false)]
    [InlineData("abc", "abc", 0.001, true)]
    [InlineData("abc", "xyz", 0.001, false)]
    [InlineData("", "", 1.0, true)]
    [InlineData("", "x", 0.001, false)]
    public void Match_means_score_at_least_threshold(string a, string b, double threshold, bool expected) =>
        Assert.Equal(expected, FuzzySimilarity.IsMatch(N(a), N(b), threshold));

    [Fact]
    public void Length_difference_beyond_the_cutoff_is_rejected_without_computing()
    {
        // k = ⌊0.2 · 20⌋ = 4 < 10: the band is never evaluated (and the result is "no match").
        Assert.False(FuzzySimilarity.IsMatch(N("abcdefghij"), N("abcdefghijKLMNOPQRST"), 0.8));
        Assert.Equal(5, FuzzySimilarity.Distance(N("abcdefghij"), N("abcdefghijKLMNOPQRST"), 4));
    }

    [Fact]
    public void Values_longer_than_1024_code_points_on_both_sides_are_only_compared_for_equality()
    {
        var a = new string('a', 1025);
        var b = new string('a', 1024) + "b";
        Assert.False(FuzzySimilarity.IsMatch(N(a), N(b), 0.5));
        Assert.True(FuzzySimilarity.IsMatch(N(a), N(a), 0.5));

        // Only one side is that long: the band is computed as usual.
        Assert.True(FuzzySimilarity.IsMatch(N(a), N(new string('a', 1024)), 0.8));
    }

    [Fact]
    public void Banded_distance_equals_the_full_dynamic_programme()
    {
        var random = new Random(4711);
        for (var round = 0; round < 3000; round++)
        {
            var a = RandomCodePoints(random);
            var b = random.Next(3) == 0 ? Mutate(a, random) : RandomCodePoints(random);
            var full = FullOsa(a, b);
            var k = random.Next(0, 14);
            var bounded = FuzzySimilarity.Distance(a, b, k);
            Assert.True(full <= k ? bounded == full : bounded == k + 1, $"a={string.Join(",", a)} b={string.Join(",", b)} k={k}: full {full}, bounded {bounded}");
        }
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Ten_thousand_comparisons_of_64_characters_take_at_most_100_ms()
    {
        // NFR (SPEC-PHASE2 §11), sequentially ~30 ms. Measured is the code, not the machine: after a warm-up run the best of up to five
        // runs counts (it stops at the first within the budget). Under the parallel unit-test run every module saturates the cores, and
        // three samples were sometimes all stretched by waits for a free core (S31 hardening); the budget itself is unchanged.
        var random = new Random(1);
        var filterText = RandomText(random, 64);
        var filter = N(filterText, caseInsensitive: true);
        // A quarter are near misses (the band is evaluated to the end), the rest unrelated texts of the same length.
        var values = Enumerable.Range(0, 10_000)
            .Select(_ => random.Next(4) == 0 ? filterText[..10] + RandomText(random, 6) + filterText[16..] : RandomText(random, 64))
            .ToArray();
        var budget = TimeSpan.FromMilliseconds(100);
        var best = TimeSpan.MaxValue;
        var samples = new List<double>();
        for (var run = 0; run <= 5 && best > budget; run++)
        {
            var watch = Stopwatch.StartNew();
            var hits = 0;
            foreach (var value in values)
            {
                hits += FuzzySimilarity.IsMatch(filter, FuzzySimilarity.Normalize(value, caseInsensitive: true), 0.8) ? 1 : 0;
            }

            watch.Stop();
            Assert.True(hits >= 0);
            if (run > 0)
            {
                samples.Add(watch.Elapsed.TotalMilliseconds);
                best = watch.Elapsed < best ? watch.Elapsed : best;
            }
        }

        Assert.True(best <= budget, $"10 000 comparisons took {string.Join("/", samples.Select(m => m.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))} ms");
    }

    private static string RandomText(Random random, int length)
    {
        const string alphabet = "abcdefghij klmnopÄÖÜäöüß";
        return new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
    }

    private static int[] RandomCodePoints(Random random) =>
        Enumerable.Range(0, random.Next(0, 12)).Select(_ => 'a' + random.Next(4)).ToArray();

    private static int[] Mutate(int[] value, Random random)
    {
        var list = value.ToList();
        for (var edits = random.Next(1, 4); edits > 0; edits--)
        {
            switch (random.Next(4))
            {
                case 0 when list.Count > 0:
                    list.RemoveAt(random.Next(list.Count));
                    break;
                case 1:
                    list.Insert(random.Next(list.Count + 1), 'a' + random.Next(4));
                    break;
                case 2 when list.Count > 0:
                    list[random.Next(list.Count)] = 'a' + random.Next(4);
                    break;
                case 3 when list.Count > 1:
                    var i = random.Next(list.Count - 1);
                    (list[i], list[i + 1]) = (list[i + 1], list[i]);
                    break;
            }
        }

        return [.. list];
    }

    /// <summary>Textbook OSA distance (full matrix) as the reference for the banded implementation.</summary>
    private static int FullOsa(int[] a, int[] b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }
}
