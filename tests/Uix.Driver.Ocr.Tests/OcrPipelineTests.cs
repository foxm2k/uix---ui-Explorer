using System.Text.Json;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Ocr.Actions;

namespace Uix.Driver.Ocr.Tests;

/// <summary>The building blocks of the OCR pipeline (pure) and the action rules for OCR targets (SPEC-PHASE5 §4.4–§4.7).</summary>
public sealed class OcrPipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Options_are_read_from_drivers_ocr_with_warnings_for_bad_values()
    {
        using var good = JsonDocument.Parse("""{"enabled":false,"language":"de-DE","upscale":"2","cacheMs":0}""");
        var options = OcrOptions.Parse(good.RootElement);
        Assert.Equal((false, "de-DE", OcrUpscale.Two, TimeSpan.Zero), (options.Enabled, options.Language, options.Upscale, options.CacheMaxAge));
        Assert.Empty(options.Warnings);

        using var numeric = JsonDocument.Parse("""{"upscale":1,"language":null}""");
        Assert.Equal(OcrUpscale.One, OcrOptions.Parse(numeric.RootElement).Upscale);

        using var bad = JsonDocument.Parse("""{"enabled":"yes","language":"not a tag!","upscale":3,"cacheMs":-1,"engine":"cloud"}""");
        var fallback = OcrOptions.Parse(bad.RootElement);
        Assert.Equal((true, null, OcrUpscale.Auto, TimeSpan.FromMilliseconds(500)), (fallback.Enabled, fallback.Language, fallback.Upscale, fallback.CacheMaxAge));
        Assert.Equal(5, fallback.Warnings.Count);
        Assert.Contains(fallback.Warnings, w => w.Contains("drivers.ocr.engine", StringComparison.Ordinal));
    }

    [Fact]
    public void Options_load_from_the_config_file_and_tolerate_a_missing_or_broken_one()
    {
        var dir = Directory.CreateTempSubdirectory("uix-ocr-");
        try
        {
            var path = Path.Combine(dir.FullName, "config.json");
            Assert.True(OcrOptions.Load(path).Enabled);
            File.WriteAllText(path, """{ /* comment */ "drivers": { "ocr": { "language": "en-US", }, }, }""");
            Assert.Equal("en-US", OcrOptions.Load(path).Language);
            File.WriteAllText(path, "{ broken");
            Assert.Single(OcrOptions.Load(path).Warnings);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(OcrUpscale.Auto, 1000, 1000, 2)]
    [InlineData(OcrUpscale.Auto, 1001, 1000, 1)]
    [InlineData(OcrUpscale.One, 10, 10, 1)]
    [InlineData(OcrUpscale.Two, 4000, 4000, 2)]
    public void Upscale_auto_doubles_hosts_up_to_one_megapixel(OcrUpscale upscale, int width, int height, int expected) =>
        Assert.Equal(expected, new OcrOptions { Upscale = upscale }.FactorFor(width, height));

    [Fact]
    public void Bilinear_enlargement_keeps_uniform_areas_and_blends_edges()
    {
        // 2 x 1: black, white.
        var image = new OcrImage(2, 1, [0, 0, 0, 255, 255, 255, 255, 255]);
        var big = OcrImaging.Upscale(image, 2);
        Assert.Equal((4, 2), (big.Width, big.Height));
        var row = Enumerable.Range(0, 4).Select(x => big.Bgra[x * 4]).ToArray();
        Assert.Equal(0, row[0]);            // clamped edge = source pixel
        Assert.InRange(row[1], 60, 68);     // 1/4 of the way to white
        Assert.InRange(row[2], 187, 195);   // 3/4
        Assert.Equal(255, row[3]);
        Assert.All(Enumerable.Range(0, 8), i => Assert.Equal(255, big.Bgra[(i * 4) + 3]));
        Assert.Same(image, OcrImaging.Upscale(image, 1));
    }

    [Fact]
    public void Crop_and_hash()
    {
        var bytes = Enumerable.Range(0, 4 * 4 * 4).Select(i => (byte)i).ToArray();
        var image = new OcrImage(4, 4, bytes);
        var part = OcrImaging.Crop(image, 1, 2, 2, 2);
        Assert.Equal(bytes.AsSpan(((2 * 4) + 1) * 4, 8).ToArray(), part.Bgra.AsSpan(0, 8).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => OcrImaging.Crop(image, 3, 0, 2, 1));

        // The alpha byte of a screen capture is undefined: it does not change the hash; colour does.
        var other = (byte[])bytes.Clone();
        other[3] ^= 0xFF;
        Assert.Equal(OcrImaging.Hash(image), OcrImaging.Hash(new OcrImage(4, 4, other)));
        other[4] ^= 1;
        Assert.NotEqual(OcrImaging.Hash(image), OcrImaging.Hash(new OcrImage(4, 4, other)));
        Assert.NotEqual(OcrImaging.Hash(image), OcrImaging.Hash(new OcrImage(2, 8, bytes)));
    }

    [Theory]
    [InlineData(500, 1000, 1)]
    [InlineData(1000, 1000, 1)]
    [InlineData(1001, 1000, 2)]
    [InlineData(2600, 1000, 3)]
    [InlineData(25000, 10000, 3)]
    public void Tiles_cover_the_image_and_their_cores_partition_it(int size, int maxTile, int expected)
    {
        var tiles = OcrTiling.Tiles(size, 10, maxTile, 200);
        Assert.Equal(expected, tiles.Count);
        Assert.All(tiles, t => Assert.True(t.Width <= maxTile && t.X >= 0 && t.X + t.Width <= size));
        for (var x = 0; x < size; x++)
        {
            Assert.Equal(1, tiles.Count(t => t.InCore(x, 0)));
            Assert.Contains(tiles, t => x >= t.X && x < t.X + t.Width);
        }
    }

    [Fact]
    public async Task The_worker_runs_jobs_one_at_a_time_on_its_own_thread()
    {
        using var worker = new OcrWorker(name: "Uix.Ocr.Test");
        Assert.False(worker.IsStarted);
        var running = 0;
        var maximum = 0;
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => worker.RunAsync(
            _ =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref maximum, now);
                threads.Add(Environment.CurrentManagedThreadId);
                Thread.Sleep(5);
                Interlocked.Decrement(ref running);
                return 0;
            },
            TimeSpan.FromSeconds(5),
            Ct)));
        Assert.Equal(1, maximum);
        Assert.Single(threads.Distinct());
        Assert.True(worker.IsStarted);
    }

    [Fact]
    public async Task Jobs_queued_before_the_shutdown_are_not_run_any_more()
    {
        var worker = new OcrWorker(name: "Uix.Ocr.Test");
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var ran = 0;
        var first = worker.RunAsync(_ =>
        {
            started.Set();
            return release.Wait(TimeSpan.FromSeconds(5));
        }, TimeSpan.FromSeconds(10), Ct);
        // Wait for the first job to run (a fixed delay raced the worker's thread start under parallel test load).
        Assert.True(started.Wait(TimeSpan.FromSeconds(5), Ct));
        var queued = worker.RunAsync(_ => Interlocked.Increment(ref ran), TimeSpan.FromSeconds(10), Ct);
        var dispose = Task.Run(worker.Dispose, Ct);
        // Release the first job only once the shutdown has begun (new jobs are refused right away), not after a fixed delay.
        var probes = new List<Task<int>>();
        for (var deadline = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < deadline; await Task.Delay(5, Ct))
        {
            probes.Add(worker.RunAsync(_ => 0, TimeSpan.FromSeconds(10), Ct));
            if (probes[^1].IsFaulted)
            {
                break;
            }
        }

        Assert.True(probes[^1].IsFaulted, "the shutdown must have begun");
        release.Set();
        await dispose;
        Assert.True(await first);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => queued);
        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task A_failing_thread_initialisation_reports_ocr_unavailable()
    {
        using var worker = new OcrWorker(() => throw new InvalidOperationException("no WinRT"));
        var error = await Assert.ThrowsAsync<OcrUnavailableException>(() => worker.RunAsync(_ => 1, TimeSpan.FromSeconds(5), Ct));
        Assert.Contains("no WinRT", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ActionKind.Click, ActionMode.Auto, "sendInput.click", null)]
    [InlineData(ActionKind.Click, ActionMode.Hardware, "sendInput.click", null)]
    [InlineData(ActionKind.Focus, ActionMode.Auto, "sendInput.click", null)]
    [InlineData(ActionKind.Click, ActionMode.Semantic, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.Type, ActionMode.Auto, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.Type, ActionMode.Hardware, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.Invoke, ActionMode.Auto, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.Invoke, ActionMode.Hardware, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.Select, ActionMode.Auto, null, PlanFailureReason.NoSemanticEquivalent)]
    [InlineData(ActionKind.SendKeys, ActionMode.Auto, null, PlanFailureReason.NoSemanticEquivalent)]
    public void Ocr_targets_only_have_hardware_clicks(ActionKind kind, ActionMode mode, string? method, PlanFailureReason? failure)
    {
        var state = OcrActionableDriver.StateFor(Word(), new ActionRequest { Kind = kind, Mode = mode });
        Assert.False(state.IsEditable);
        Assert.Null(state.SemanticMethod);
        Assert.Equal((4242, 100L), (state.ProcessId, state.TopLevelWindow)); // the guard's process: the host's top-level window
        var outcome = ActionPlanner.Plan(new ActionRequest { Kind = kind, Mode = mode }, state, semanticAllowed: true, hardwareAllowed: true);
        Assert.Equal(method, outcome.Plan?.Method);
        Assert.Equal(failure, outcome.Failure);
        if (method is not null)
        {
            Assert.Equal(ActionMode.Hardware, outcome.Plan!.Mode);
            Assert.True(ActionabilityRules.RequiresVisible(kind, outcome.Plan));
            Assert.True(ActionabilityRules.RequiresStable(kind, outcome.Plan));
            Assert.True(ActionabilityRules.RequiresReceivesEvents(kind, outcome.Plan, semanticTargetsPoint: false));
        }
    }

    [Fact]
    public void Without_hardware_in_the_policy_ocr_clicks_are_denied_as_mode_not_allowed()
    {
        var request = new ActionRequest { Kind = ActionKind.Click };
        var outcome = ActionPlanner.Plan(request, OcrActionableDriver.StateFor(Word(), request), semanticAllowed: true, hardwareAllowed: false);
        Assert.Equal(PlanFailureReason.ModeNotAllowed, outcome.Failure);
    }

    [Fact]
    public void Focus_of_other_drivers_still_has_no_hardware_path()
    {
        var state = new ActionTargetState { IsEnabled = true, HardwarePossible = true, SemanticMethod = null };
        var outcome = ActionPlanner.Plan(new ActionRequest { Kind = ActionKind.Focus, Mode = ActionMode.Hardware }, state, true, true);
        Assert.Equal(PlanFailureReason.Unsupported, outcome.Failure);
    }

    private static OcrHandle Word()
    {
        var host = new OcrHost(new Uix.Tests.Shared.FakeNode("window"), 100, 4242, "app.exe", new NodeBounds(0, 0, 500, 500), new NodeBounds(0, 0, 500, 500));
        var word = new OcrWordBox("Speichern", new NodeBounds(20, 20, 70, 16));
        return new OcrHandle(host, OcrVocabulary.Word, new OcrLineBox("Speichern", word.Bounds, [word]), word);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
