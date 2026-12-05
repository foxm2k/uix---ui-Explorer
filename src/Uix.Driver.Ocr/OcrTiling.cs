using Uix.Core.Drivers;

namespace Uix.Driver.Ocr;

/// <summary>
/// One tile of an image (image pixels) and its core: the part a word's centre must lie in to belong to this tile. Cores of
/// neighbouring tiles meet in the middle of their overlap, so every word is kept exactly once (SPEC-PHASE5 §4.4).
/// </summary>
public readonly record struct OcrTile(int X, int Y, int Width, int Height, int CoreLeft, int CoreTop, int CoreRight, int CoreBottom)
{
    public bool InCore(double x, double y) => x >= CoreLeft && x < CoreRight && y >= CoreTop && y < CoreBottom;
}

/// <summary>Images larger than the engine accepts: overlapping tiles, words deduplicated at the edges, split lines joined.</summary>
public static class OcrTiling
{
    /// <summary>Tiles of at most <paramref name="maxTile"/> pixels per edge with <paramref name="overlap"/> pixels overlap.</summary>
    public static IReadOnlyList<OcrTile> Tiles(int width, int height, int maxTile, int overlap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTile, 1);
        overlap = Math.Clamp(overlap, 0, maxTile / 2);
        var xs = Spans(width, maxTile, overlap);
        var ys = Spans(height, maxTile, overlap);
        var tiles = new List<OcrTile>(xs.Count * ys.Count);
        foreach (var y in ys)
        {
            foreach (var x in xs)
            {
                tiles.Add(new OcrTile(x.Start, y.Start, x.Length, y.Length, x.CoreStart, y.CoreStart, x.CoreEnd, y.CoreEnd));
            }
        }

        return tiles;
    }

    /// <summary>
    /// Engine result of one tile → screen pixels: image coordinates divided by the enlargement <paramref name="factor"/> (left/top
    /// rounded down, right/bottom up), plus the tile's screen origin. Line rectangles are the union of their words; lines without
    /// words are dropped.
    /// </summary>
    public static IReadOnlyList<OcrLineBox> ToScreen(OcrEngineResult result, int factor, int originX, int originY)
    {
        ArgumentNullException.ThrowIfNull(result);
        var lines = new List<OcrLineBox>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var words = line.Words
                .Where(w => w.Width > 0 && w.Height > 0 && !string.IsNullOrWhiteSpace(w.Text))
                .Select(w =>
                {
                    var left = (int)Math.Floor(w.X / factor);
                    var top = (int)Math.Floor(w.Y / factor);
                    var right = (int)Math.Ceiling((w.X + w.Width) / factor);
                    var bottom = (int)Math.Ceiling((w.Y + w.Height) / factor);
                    return new OcrWordBox(w.Text, new NodeBounds(originX + left, originY + top, Math.Max(1, right - left), Math.Max(1, bottom - top)));
                })
                .ToArray();
            if (words.Length > 0)
            {
                lines.Add(new OcrLineBox(string.IsNullOrWhiteSpace(line.Text) ? string.Join(' ', words.Select(w => w.Text)) : line.Text, Union(words), words));
            }
        }

        return lines;
    }

    /// <summary>
    /// Lines of several tiles (screen pixels) → one list: a word is kept only in the tile whose core contains its centre; a line cut
    /// by a vertical tile edge is joined again with its other part (same row: vertical overlap ≥ half the lower height, horizontal gap
    /// at most twice the line height). Reading order: top to bottom, then left to right.
    /// </summary>
    public static IReadOnlyList<OcrLineBox> Merge(IReadOnlyList<(OcrTile Tile, IReadOnlyList<OcrLineBox> Lines)> tiles, int areaX, int areaY)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        var parts = new List<(int Tile, List<OcrWordBox> Words)>();
        for (var t = 0; t < tiles.Count; t++)
        {
            var (tile, lines) = tiles[t];
            foreach (var line in lines)
            {
                var kept = line.Words.Where(w => tile.InCore(w.Bounds.X + (w.Bounds.Width / 2.0) - areaX, w.Bounds.Y + (w.Bounds.Height / 2.0) - areaY)).ToList();
                if (kept.Count > 0)
                {
                    parts.Add((t, kept));
                }
            }
        }

        var merged = new List<(HashSet<int> Tiles, List<OcrWordBox> Words)>();
        foreach (var (tile, words) in parts.OrderBy(p => Union(p.Words).Y).ThenBy(p => Union(p.Words).X))
        {
            var bounds = Union(words);
            var target = merged.FirstOrDefault(m => !m.Tiles.Contains(tile) && SameRow(Union(m.Words), bounds));
            if (target.Words is null)
            {
                merged.Add(([tile], words));
            }
            else
            {
                target.Tiles.Add(tile);
                target.Words.AddRange(words);
                target.Words.Sort((a, b) => a.Bounds.X.CompareTo(b.Bounds.X));
            }
        }

        return merged
            .Select(m => new OcrLineBox(string.Join(' ', m.Words.Select(w => w.Text)), Union(m.Words), m.Words.ToArray()))
            .OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X)
            .ToArray();
    }

    /// <summary>The smallest rectangle around all words.</summary>
    public static NodeBounds Union(IReadOnlyCollection<OcrWordBox> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var left = words.Min(w => w.Bounds.Left);
        var top = words.Min(w => w.Bounds.Top);
        var right = words.Max(w => w.Bounds.Right);
        var bottom = words.Max(w => w.Bounds.Bottom);
        return new NodeBounds(left, top, (int)(right - left), (int)(bottom - top));
    }

    private static bool SameRow(NodeBounds a, NodeBounds b)
    {
        var overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        var height = Math.Max(a.Height, b.Height);
        var gap = Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right);
        return overlap >= Math.Min(a.Height, b.Height) / 2.0 && gap <= 2L * height;
    }

    private static List<Span> Spans(int size, int maxTile, int overlap)
    {
        if (size <= maxTile)
        {
            return [new Span(0, size, 0, size)];
        }

        var step = maxTile - overlap;
        var starts = new List<int>();
        for (var start = 0; ; start += step)
        {
            if (start + maxTile >= size)
            {
                starts.Add(Math.Max(0, size - maxTile));
                break;
            }

            starts.Add(start);
        }

        var spans = new List<Span>(starts.Count);
        for (var i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            var end = Math.Min(size, start + maxTile);
            var coreStart = i == 0 ? 0 : (start + Math.Min(size, starts[i - 1] + maxTile)) / 2;
            var coreEnd = i == starts.Count - 1 ? size : (starts[i + 1] + end) / 2;
            spans.Add(new Span(start, end - start, coreStart, coreEnd));
        }

        return spans;
    }

    private readonly record struct Span(int Start, int Length, int CoreStart, int CoreEnd);
}
