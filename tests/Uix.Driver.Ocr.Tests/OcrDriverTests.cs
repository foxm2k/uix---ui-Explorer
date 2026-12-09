using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;

namespace Uix.Driver.Ocr.Tests;

/// <summary>AK-O1: the OCR driver against fakes – roles, identity, stale check, tiles, occlusion, cache, generator profile.</summary>
public sealed class OcrDriverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Words_and_lines_of_the_canvas_are_found_with_their_rectangles()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung", "Nummer", "4711").Line(140, 200, "Summe", "128,50");

        var words = await MatchAsync(h, "window[aid=\"OcrForm\"] >> pane[aid=\"Canvas\"] >> ocr::word");
        Assert.Equal(["Rechnung", "Nummer", "4711", "Summe", "128,50"], words.Select(w => w.GetAttribute("name")));
        foreach (var word in words)
        {
            Assert.Equal(h.Screen.Word(word.GetAttribute("name")!).Bounds, word.Bounds); // 2x upscaled and mapped back exactly
            Assert.Equal("ocr", word.GetAttribute("fw"));
        }

        var lines = await MatchAsync(h, "window[aid=\"OcrForm\"] >> pane[aid=\"Canvas\"] > ocr::line");
        Assert.Equal(["Rechnung Nummer 4711", "Summe 128,50"], lines.Select(l => l.GetAttribute("name")));
        Assert.Equal(new NodeBounds(140, 160, 64 + 12 + 48 + 12 + 32, 20), lines[0].Bounds);

        // Children: a line's words; the region itself is transparent (never a match).
        var inLine = await MatchAsync(h, "window[aid=\"OcrForm\"] >> ocr::line[name~=\"Summe 128,5O\"] > ocr::word");
        Assert.Equal(["Summe", "128,50"], inLine.Select(w => w.GetAttribute("name")));
        Assert.Empty(await MatchAsync(h, "window[aid=\"OcrForm\"] >> ocr::region"));
    }

    [Fact]
    public async Task Fuzzy_and_spatial_anchors_work_on_ocr_text()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Netto", "Wert").Line(400, 160, "Brutto", "Wert");
        var wert = await MatchAsync(h, "window >> ocr::word[name~=\"Wort\" 0.7]");
        Assert.Equal(2, wert.Count);
        var right = Assert.Single(await MatchAsync(h, "window >> ocr::word[name=\"Wert\"]:right-of(ocr::word[name=\"Brutto\"])"));
        Assert.Equal(h.Screen.Words[3].Bounds, right.Bounds);
    }

    [Fact]
    public async Task Hosts_without_a_visible_area_have_no_region()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung");
        Assert.Single((await h.Driver.AttachAsync(h.Window, Combinator.Descendant, Ct)).Candidates);
        Assert.Empty((await h.Driver.AttachAsync(h.Desktop, Combinator.Descendant, Ct)).Candidates); // never the whole desktop
        h.Canvas.IsOffscreen = true;
        Assert.Empty((await h.Driver.AttachAsync(h.Canvas, Combinator.Child, Ct)).Candidates);
        h.Canvas.IsOffscreen = false;
        h.Canvas.Bounds = new NodeBounds(5000, 5000, 100, 100); // outside its window
        Assert.Empty((await h.Driver.AttachAsync(h.Canvas, Combinator.Child, Ct)).Candidates);
        h.Canvas.Bounds = null;
        Assert.Empty((await h.Driver.AttachAsync(h.Canvas, Combinator.Child, Ct)).Candidates);
        Assert.Equal(0, h.Engine.Calls); // attaching never recognises
    }

    [Fact]
    public async Task A_host_without_own_window_finds_its_top_level_window_by_process()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung");
        h.Canvas.NativeWindow = 0;
        h.Hosts.Pids[h.Canvas.Identity] = 4242;
        var region = Assert.Single((await h.Driver.AttachAsync(h.Canvas, Combinator.Child, Ct)).Candidates);
        Assert.Equal(100, ((OcrNode)region).Handle.Host!.TopLevelWindow);
        Assert.Same(h.Canvas, region.AttachHost);
    }

    [Fact]
    public async Task Identity_is_window_relative_and_independent_of_the_host_element()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung");
        var viaWindow = Assert.Single(await MatchAsync(h, "window >> ocr::word"));
        var viaCanvas = Assert.Single(await MatchAsync(h, "window >> pane[aid=\"Canvas\"] >> ocr::word"));
        Assert.Equal(viaWindow.Identity, viaCanvas.Identity);
        Assert.StartsWith("word|64|", viaWindow.Identity, StringComparison.Ordinal);

        // Same text elsewhere = another element; same place after a 1 px shift within the 4 px grid cell = the same one.
        h.Screen.Line(140, 300, "Rechnung");
        var both = await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(2, both.Select(w => w.Identity).Distinct().Count());
    }

    [Fact]
    public async Task Stale_check_finds_the_word_again_within_three_pixels_only()
    {
        using var h = new OcrHarness(new OcrOptions { CacheMaxAge = TimeSpan.Zero });
        h.Screen.Line(140, 160, "Rechnung", "Kunde");
        var word = (OcrNode)Assert.Single(await MatchAsync(h, "window >> ocr::word[name=\"Kunde\"]"));
        var original = h.Screen.Word("Kunde");

        h.Screen.Words[1] = original with { Bounds = original.Bounds with { X = original.Bounds.X + 2, Y = original.Bounds.Y - 3 } };
        var moved = await h.Driver.ResolveAsync(word.Handle, Ct);
        Assert.Equal(h.Screen.Words[1].Bounds, moved.Bounds);

        h.Screen.Words[1] = original with { Bounds = original.Bounds with { X = original.Bounds.X + 5 } };
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.ResolveAsync(word.Handle, Ct));

        h.Screen.Words[1] = original with { Text = "Kunden" };
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.ResolveAsync(word.Handle, Ct));

        h.Screen.Words[1] = original;
        Assert.Equal(original.Bounds, (await h.Driver.ResolveAsync(word.Handle, Ct)).Bounds);
        h.Hosts.Gone.Add(h.Window);
        await Assert.ThrowsAsync<ElementStaleException>(() => h.Driver.ResolveAsync(word.Handle, Ct));
    }

    [Fact]
    public async Task Words_covered_by_another_window_are_dropped()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Geheimtext", "Sichtbar").Line(140, 200, "Frei");
        var secret = h.Screen.Word("Geheimtext").Bounds;
        h.Screen.Windows.Insert(0, new FakeWindow(900, 777, new NodeBounds(secret.X - 4, secret.Y - 4, secret.Width + 8, secret.Height + 8)));

        var words = await MatchAsync(h, "window[aid=\"OcrForm\"] >> ocr::word");
        Assert.Equal(["Sichtbar", "Frei"], words.Select(w => w.GetAttribute("name")));
        var line = (await MatchAsync(h, "window[aid=\"OcrForm\"] >> ocr::line"))[0];
        Assert.Equal("Sichtbar", line.GetAttribute("name")); // rebuilt from the visible words
        Assert.Equal(h.Screen.Word("Sichtbar").Bounds, line.Bounds);

        // A host that lies partly outside the screen only recognises the visible part.
        h.Screen.Windows.RemoveAt(0);
        h.Screen.VirtualScreen = new NodeBounds(0, 0, 400, 4000);
        await MatchAsync(h, "window[aid=\"OcrForm\"] >> ocr::word");
        Assert.Equal((2 * 300, 2 * 600), h.Engine.Images[^1]);
    }

    [Fact]
    public async Task Large_hosts_are_recognised_in_overlapping_tiles_without_duplicates()
    {
        // Engine limit 1000 px, host 2600 x 400 (> 1 megapixel → no enlargement): three tiles side by side.
        using var h = new OcrHarness(new OcrOptions { TileOverlap = 200 }, maxImageDimension: 1000, window: new NodeBounds(0, 0, 2600, 400));
        var words = Enumerable.Range(0, 30).Select(i => $"w{i:00}x").ToArray();
        h.Screen.Line(10, 50, words);
        h.Screen.Line(880, 120, "Kante", "geteilt"); // around the first tile edge (tile 0: 0..1000, tile 1: 800..1800)

        var found = await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(words.Concat(["Kante", "geteilt"]).Order(StringComparer.Ordinal), found.Select(w => w.GetAttribute("name")!).Order(StringComparer.Ordinal));
        foreach (var word in found)
        {
            Assert.Equal(h.Screen.Word(word.GetAttribute("name")!).Bounds, word.Bounds);
        }

        Assert.Equal(3, h.Engine.Calls);
        Assert.All(h.Engine.Images, size => Assert.True(size.Width <= 1000 && size.Height <= 1000));
        var lines = await MatchAsync(h, "window >> ocr::line");
        Assert.Equal(["w00x w01x", "Kante geteilt"], lines.Select(l => string.Join(' ', l.GetAttribute("name")!.Split(' ').Take(2))));
        Assert.Equal(30, lines[0].GetAttribute("name")!.Split(' ').Length); // the long line is joined across all tiles
    }

    [Fact]
    public async Task Unchanged_pixels_reuse_the_recognition_for_the_cache_age()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung");
        await MatchAsync(h, "window >> ocr::word");
        await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(1, h.Engine.Calls);
        Assert.Equal(2, h.Screen.Captures); // always captured (cheap), recognised once
        Assert.Equal(1, h.Driver.Diagnostics.CacheHits);

        h.Clock.Advance(501);
        await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(2, h.Engine.Calls); // too old

        h.Screen.Line(140, 300, "Neu");
        var words = await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(3, h.Engine.Calls); // other pixels
        Assert.Equal(2, words.Count);
    }

    [Fact]
    public async Task Hit_tests_renew_the_cache_ahead_of_its_expiry()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung");
        var word = h.Screen.Word("Rechnung").Bounds;
        Assert.Equal("Rechnung", (await h.Driver.FromPointAsync(word.X + 5, word.Y + 5, Ct))!.GetAttribute("name"));
        Assert.Equal(1, h.Engine.Calls);

        h.Clock.Advance(300); // older than half the cache age
        Assert.NotNull(await h.Driver.FromPointAsync(word.X + 5, word.Y + 5, Ct));
        await WaitUntilAsync(() => h.Engine.Calls == 2);

        // A selector search does not renew ahead.
        h.Clock.Advance(300);
        await MatchAsync(h, "window >> ocr::word");
        await Task.Delay(100, Ct);
        Assert.Equal(2, h.Engine.Calls);
    }

    [Fact]
    public async Task Hit_test_returns_word_line_or_region_and_nothing_on_the_desktop()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Rechnung", "Kunde");
        var kunde = h.Screen.Word("Kunde").Bounds;
        var hit = await h.Driver.FromPointAsync(kunde.X + 2, kunde.Y + 2, Ct);
        Assert.Equal(("word", "Kunde"), (hit!.Role, hit.GetAttribute("name")));
        var gap = await h.Driver.FromPointAsync(kunde.X - 6, kunde.Y + 2, Ct);
        Assert.Equal(("line", "Rechnung Kunde"), (gap!.Role, gap.GetAttribute("name")));
        var empty = await h.Driver.FromPointAsync(600, 500, Ct);
        Assert.Equal("region", empty!.Role);
        Assert.Same(h.Window, empty.AttachHost);
        Assert.Null(await h.Driver.FromPointAsync(5000, 3000, Ct)); // desktop

        var path = await h.Driver.GetPathAsync(hit, Ct);
        Assert.Equal(["root", "region", "line", "word"], path.Select(n => n.Role));
        var (root, chain) = await CrossTech.GetChainAsync(hit, h.Drivers, Ct);
        Assert.Same(h.Desktop, root);
        Assert.Equal(["window", "line", "word"], chain.Select(n => n.Role));
    }

    [Fact]
    public async Task Generator_uses_fuzzy_names_and_a_spatial_anchor_before_nth()
    {
        using var h = new OcrHarness();
        h.Screen.Line(140, 160, "Netto", "Wert").Line(400, 160, "Brutto", "Wert").Line(140, 260, "Rechnung");
        var all = await MatchAsync(h, "window >> ocr::word");

        var unique = await SelectorGenerator.GenerateAsync(all.Single(w => w.GetAttribute("name") == "Rechnung"), h.Drivers, Ct);
        Assert.True(unique.Unique);
        Assert.Equal("window[aid=\"OcrForm\", process=\"Uix.TestApp.WinForms.exe\"] >> ocr::word[name~=\"Rechnung\"]", unique.Text);

        var second = await SelectorGenerator.GenerateAsync(all.Where(w => w.GetAttribute("name") == "Wert").ElementAt(1), h.Drivers, Ct);
        Assert.True(second.Unique);
        Assert.Matches(@"^window\[aid=""OcrForm"", process=""Uix\.TestApp\.WinForms\.exe""\] >> ocr::word\[name~=""Wert""\]:(right-of|near)\(word\[name~=""Brutto""\]\)$", second.Text);
        Assert.Equal(all[3].Identity, Assert.Single(await MatchAsync(h, second.Text)).Identity);

        var attribute = second.Model.Segments[^1].Attribute("name")!;
        Assert.Equal((FilterOp.Fuzzy, "Wert"), (attribute.Op, attribute.Value));
        Assert.Equal(FilterOp.Fuzzy, attribute.Op);
    }

    [Fact]
    public async Task A_disabled_driver_or_missing_language_is_unavailable_and_never_recognises()
    {
        using var off = new OcrHarness(new OcrOptions { Enabled = false });
        Assert.False(off.Driver.Availability.IsReady);
        Assert.Contains("disabled", off.Driver.Availability.Reason, StringComparison.Ordinal);
        await Assert.ThrowsAsync<OcrUnavailableException>(() => off.Driver.FromPointAsync(200, 200, Ct));
        Assert.Equal(0, off.Engine.Calls);

        using var h = new OcrHarness();
        Assert.True(h.Driver.Availability.IsReady); // not probed yet
        h.Factory.Language = null;
        var probe = await h.Driver.ProbeAsync(Ct);
        Assert.Null(probe.Language);
        Assert.False(h.Driver.Availability.IsReady);
        Assert.False(h.Driver.Recognizer.IsLoaded); // the probe does not start the OCR worker
        Assert.Equal(0, h.Factory.Creates);
    }

    [Fact]
    public async Task The_engine_runs_on_one_worker_and_a_hung_run_times_out()
    {
        // Long enough for the normal runs on a saturated machine; failing fast below means clearly less than this limit.
        using var h = new OcrHarness(new OcrOptions { RunTimeout = TimeSpan.FromSeconds(2) });
        h.Screen.Line(140, 160, "Rechnung");
        await MatchAsync(h, "window >> ocr::word");
        var worker = h.Engine.WorkerThread;
        h.Clock.Advance(1000);
        await MatchAsync(h, "window >> ocr::word");
        Assert.Equal(worker, h.Engine.WorkerThread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, worker);

        using var gate = new ManualResetEventSlim(false);
        h.Engine.Gate = gate;
        h.Clock.Advance(1000);
        await Assert.ThrowsAsync<TimeoutException>(() => h.Driver.FromPointAsync(150, 165, Ct));

        // While the worker is stuck, further runs fail fast instead of queueing.
        await Task.Delay(350, Ct);
        h.Screen.Line(140, 300, "Neu");
        var started = DateTime.UtcNow;
        await Assert.ThrowsAsync<TimeoutException>(() => h.Driver.FromPointAsync(150, 165, Ct));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1));
        gate.Set();
    }

    [Fact]
    public void Vocabulary_knows_the_ocr_roles_and_keys()
    {
        using var h = new OcrHarness();
        var analysis = SelectorEngine.Analyze("window >> ocr::word[aid=\"x\"]", h.Drivers);
        Assert.Contains(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(SelectorEngine.Analyze("window >> pane >> ocr::line[name~=\"Summe\", fw=\"ocr\"] > ocr::word", h.Drivers).Ok);
        Assert.True(h.Driver.CanAttachTo("uia"));
        Assert.False(h.Driver.CanAttachTo("cdp"));
    }

    private static async Task<IReadOnlyList<INode>> MatchAsync(OcrHarness h, string selector)
    {
        var analysis = SelectorEngine.Analyze(selector, h.Drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));
        return (await SelectorMatcher.MatchAsync(analysis.Ast!, h.Drivers, MatchOptions.Default, Ct)).Matches;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.True(condition());
    }
}
