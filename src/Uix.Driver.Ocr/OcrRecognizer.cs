using Uix.Core.Drivers;

namespace Uix.Driver.Ocr;

/// <summary>A recognised word in physical screen pixels.</summary>
public sealed record OcrWordBox(string Text, NodeBounds Bounds);

/// <summary>A recognised line in physical screen pixels (rectangle = union of its words), words in reading order.</summary>
public sealed record OcrLineBox(string Text, NodeBounds Bounds, IReadOnlyList<OcrWordBox> Words);

/// <summary>The recognition of one screen area (before the per-host visibility filter).</summary>
/// <param name="At">When the pixels were recognised.</param>
public sealed record OcrScan(NodeBounds Area, IReadOnlyList<OcrLineBox> Lines, DateTimeOffset At, string Language);

/// <summary>Counters for tests and the AK-O3 proof that nothing is recognised without an explicit <c>ocr::</c>/<c>tech: "ocr"</c>.</summary>
public sealed class OcrDiagnostics
{
    private long _captures;
    private long _recognitions;
    private long _engineCalls;
    private long _cacheHits;

    /// <summary>Screen captures for OCR.</summary>
    public long Captures => Interlocked.Read(ref _captures);

    /// <summary>Recognitions of an area (one per cache miss).</summary>
    public long Recognitions => Interlocked.Read(ref _recognitions);

    /// <summary>Engine calls (one per tile).</summary>
    public long EngineCalls => Interlocked.Read(ref _engineCalls);

    public long CacheHits => Interlocked.Read(ref _cacheHits);

    internal void Captured() => Interlocked.Increment(ref _captures);

    internal void Recognized() => Interlocked.Increment(ref _recognitions);

    internal void EngineCalled() => Interlocked.Increment(ref _engineCalls);

    internal void Hit() => Interlocked.Increment(ref _cacheHits);
}

/// <summary>
/// Capture → cache → (tiles, enlargement) → engine → screen coordinates (SPEC-PHASE5 §4.4). The capture is always taken (cheap);
/// an unchanged image of the same area (same pixel hash) reuses the last recognition up to <see cref="OcrOptions.CacheMaxAge"/>
/// (D6). Hit tests renew an entry in the background once it is half that old (refresh-ahead). The engine runs only on the
/// <see cref="OcrWorker"/>, created there on first use; identical concurrent requests share one run.
/// </summary>
public sealed class OcrRecognizer : IDisposable
{
    /// <summary>Areas kept in the cache (hosts differ per selector segment; old entries go first).</summary>
    public const int MaxCacheEntries = 32;

    private readonly OcrOptions _options;
    private readonly IOcrScreen _screen;
    private readonly IOcrEngineFactory _factory;
    private readonly TimeProvider _time;
    private readonly OcrWorker _worker;
    private readonly object _gate = new();
    private readonly Dictionary<NodeBounds, CacheEntry> _cache = [];
    private readonly Dictionary<(NodeBounds, ulong), Task<OcrScan>> _running = []; // under _gate
    private IOcrEngine? _engine;
    private OcrEngineProbe? _probe;

    public OcrRecognizer(OcrOptions options, IOcrScreen screen, IOcrEngineFactory factory, TimeProvider? time = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _screen = screen ?? throw new ArgumentNullException(nameof(screen));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _time = time ?? TimeProvider.System;
        _worker = new OcrWorker(factory.InitializeThread, () =>
        {
            _engine?.Dispose(); // engine references belong to the worker thread
            _engine = null;
            factory.UninitializeThread();
        });
    }

    public OcrDiagnostics Diagnostics { get; } = new();

    /// <summary>The worker thread has been started (anything at all was asked of OCR).</summary>
    public bool IsLoaded => _worker.IsStarted;

    internal OcrWorker Worker => _worker;

    /// <summary>
    /// Which language the engine would use and what is installed (cached after the first answer). Runs on a short-lived thread of its
    /// own, so the OCR worker and the engine are still only created by the first explicit use (SPEC-PHASE5 §4.2).
    /// </summary>
    public async Task<OcrEngineProbe> ProbeAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _probe) is { } probe)
        {
            return probe;
        }

        var answer = new TaskCompletionSource<OcrEngineProbe>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                _factory.InitializeThread();
                try
                {
                    answer.TrySetResult(_factory.Probe(_options.Language));
                }
                finally
                {
                    _factory.UninitializeThread();
                }
            }
            catch (Exception ex)
            {
                answer.TrySetException(ex);
            }
        })
        { IsBackground = true, Name = "Uix.Ocr.Probe" };
        thread.Start();
        try
        {
            probe = await answer.Task.WaitAsync(_options.RunTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever goes wrong, the status must not stay "not probed yet" (invariant 14: a reason instead).
            probe = new OcrEngineProbe(null, [], ex is TimeoutException ? "The OCR language probe did not answer in time." : ex.Message);
        }

        Volatile.Write(ref _probe, probe);
        return probe;
    }

    /// <summary>The recognition of <paramref name="area"/> (physical pixels, non-empty, on the screen).</summary>
    /// <param name="hitTest">A hit test (picker, <c>element.fromPoint</c>): renews a cached result ahead of its expiry.</param>
    /// <exception cref="OcrUnavailableException">No OCR language.</exception>
    /// <exception cref="TimeoutException">The recognition took longer than <see cref="OcrOptions.RunTimeout"/>.</exception>
    public async Task<OcrScan> ScanAsync(NodeBounds area, bool hitTest, CancellationToken cancellationToken)
    {
        if (area.IsEmpty)
        {
            throw new ArgumentException("The OCR area is empty.", nameof(area));
        }

        var image = await Task.Run(() => _screen.Capture(area), cancellationToken).ConfigureAwait(false);
        Diagnostics.Captured();
        var hash = OcrImaging.Hash(image);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_options.CacheMaxAge > TimeSpan.Zero && _cache.TryGetValue(area, out var entry) && entry.Hash == hash && now - entry.Scan.At <= _options.CacheMaxAge)
            {
                Diagnostics.Hit();
                entry.LastUsed = now;
                if (hitTest && now - entry.Scan.At > _options.CacheMaxAge / 2 && !_running.ContainsKey((area, hash)))
                {
                    // Refresh-ahead (hovering with tech "ocr"): the result goes into the cache; a failure only means no refresh.
                    _ = RecognizeSharedAsync(area, hash, image, CancellationToken.None)
                        .ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }

                return entry.Scan;
            }
        }

        return await RecognizeSharedAsync(area, hash, image, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Drops all cached recognitions (tests).</summary>
    public void ClearCache()
    {
        lock (_gate)
        {
            _cache.Clear();
        }
    }

    public void Dispose() => _worker.Dispose();

    /// <summary>One run per area and pixel hash: concurrent requests share it (exactly one is started, under <c>_gate</c>).</summary>
    private Task<OcrScan> RecognizeSharedAsync(NodeBounds area, ulong hash, OcrImage image, CancellationToken cancellationToken)
    {
        Task<OcrScan>? task;
        lock (_gate)
        {
            if (!_running.TryGetValue((area, hash), out task))
            {
                var source = new TaskCompletionSource<OcrScan>(TaskCreationOptions.RunContinuationsAsynchronously);
                task = source.Task;
                _running[(area, hash)] = task;
                _ = RecognizeAsync(area, hash, image, source);
            }
        }

        return task.WaitAsync(cancellationToken);
    }

    /// <summary>Runs the recognition and publishes it; the only place that removes the entry from <c>_running</c>.</summary>
    private async Task RecognizeAsync(NodeBounds area, ulong hash, OcrImage image, TaskCompletionSource<OcrScan> source)
    {
        await Task.Yield(); // leave the caller's lock
        try
        {
            var scan = await _worker.RunAsync(ct => Recognize(area, image, ct), _options.RunTimeout, CancellationToken.None).ConfigureAwait(false);
            lock (_gate)
            {
                if (_cache.Count >= MaxCacheEntries && !_cache.ContainsKey(area))
                {
                    _cache.Remove(_cache.MinBy(e => e.Value.LastUsed).Key);
                }

                _cache[area] = new CacheEntry(hash, scan) { LastUsed = scan.At };
                _running.Remove((area, hash));
            }

            source.SetResult(scan);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _running.Remove((area, hash));
            }

            source.SetException(ex);
        }
    }

    /// <summary>On the worker: tiles, enlargement, engine, back to screen coordinates.</summary>
    private OcrScan Recognize(NodeBounds area, OcrImage image, CancellationToken cancellationToken)
    {
        var engine = _engine ??= _factory.Create(_options.Language);
        Diagnostics.Recognized();
        var factor = _options.FactorFor(area.Width, area.Height);
        var tiles = OcrTiling.Tiles(image.Width, image.Height, Math.Max(1, engine.MaxImageDimension / factor), _options.TileOverlap);
        var perTile = new List<(OcrTile Tile, IReadOnlyList<OcrLineBox> Lines)>(tiles.Count);
        foreach (var tile in tiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = OcrImaging.Upscale(OcrImaging.Crop(image, tile.X, tile.Y, tile.Width, tile.Height), factor);
            Diagnostics.EngineCalled();
            var result = engine.Recognize(part, cancellationToken);
            perTile.Add((tile, OcrTiling.ToScreen(result, factor, area.X + tile.X, area.Y + tile.Y)));
        }

        var lines = tiles.Count == 1 ? perTile[0].Lines : OcrTiling.Merge(perTile, area.X, area.Y);
        return new OcrScan(area, lines, _time.GetUtcNow(), engine.Language);
    }

    private sealed class CacheEntry(ulong hash, OcrScan scan)
    {
        public ulong Hash { get; } = hash;

        public OcrScan Scan { get; } = scan;

        public DateTimeOffset LastUsed { get; set; }
    }
}
