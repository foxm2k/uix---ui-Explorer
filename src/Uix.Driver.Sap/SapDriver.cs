using System.Collections.Concurrent;
using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Sap.Com;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Sap;

public enum SapPropertyKind
{
    String,
    Int,
    Bool,
    Rect,
}

/// <summary>One row of <c>element.properties</c> for a SAP element.</summary>
public sealed record SapProperty(string Name, string? Value, SapPropertyKind Kind);

/// <summary>Driver status computed without COM (SPEC-PHASE6 §11.7).</summary>
/// <param name="Disabled">Configured off (<c>drivers.sap.enabled: false</c>).</param>
public sealed record SapStatus(DriverAvailability Availability, string Detail, bool Disabled);

/// <summary>
/// SAP GUI Scripting driver <c>sap::</c> (SPEC-PHASE6 §11, ARCHITECTURE §6.4, §17.5), clean-room over late-bound <c>IDispatch</c>
/// behind <see cref="ISapGuiApi"/>:
/// <list type="bullet">
/// <item>Explicit only: COM runs only for <c>sap::</c> segments, <c>tech: "sap"</c> hit tests and inspection of <c>sap</c> elements; claims
/// and the driver status use window class, process image and registry reads (invariant 26).</item>
/// <item>One STA lane per SAP process with a message pump; before every call a <c>WM_NULL</c> probe of the window, and <c>session.Busy</c>
/// (busy → <see cref="SapBusyException"/>, in searches a skipped part); watchdog per call; references are released on the lane.</item>
/// <item>Elements are <see cref="SapHandle"/>s (pure data) found again by <c>FindById</c>; another screen → <see cref="ElementStaleException"/>.</item>
/// <item>Tables and grids are never scrolled: only loaded rows have cells and texts.</item>
/// </list>
/// </summary>
public sealed partial class SapDriver : IDriver, IDisposable
{
    public const string TechName = "sap";

    public const string DesktopClass = "#32769";

    private readonly Lazy<WorkerPool<SapContext>> _pool;
    private readonly ISapGuiApiFactory _factory;
    private readonly ISapEnvironment _environment;
    private readonly ISapWindowPlatform _platform;
    private readonly ConcurrentDictionary<int, string?> _processNames = new();
    private readonly int _ownProcessId = Environment.ProcessId;
    private readonly Lock _statusGate = new();
    private (SapStatus Status, long At)? _status;
    private int _disposed;

    public SapDriver(SapOptions? options = null, ISapGuiApiFactory? factory = null, ISapEnvironment? environment = null, ISapWindowPlatform? platform = null)
    {
        Options = options ?? new SapOptions();
        _factory = factory ?? NativeSapGuiApi.Factory;
        _environment = environment ?? WindowsSapEnvironment.Instance;
        _platform = platform ?? Win32SapWindowPlatform.Instance;
        _pool = new Lazy<WorkerPool<SapContext>>(CreatePool, LazyThreadSafetyMode.ExecutionAndPublication);
        Root = new SapNode(null, SapHandle.DriverRoot);
    }

    public SapOptions Options { get; }

    internal ISapWindowPlatform Platform => _platform;

    /// <summary>Call, apartment and thread counters (explicit-only test, leak checks).</summary>
    public SapDiagnostics Diagnostics { get; } = new();

    public string Tech => TechName;

    public DriverVocabulary Vocabulary => SapVocabulary.Vocabulary;

    public GeneratorProfile Generation => SapVocabulary.Generation;

    /// <summary>The driver root: its children are the window objects of the visible SAP windows.</summary>
    public SapNode Root { get; }

    public DriverAvailability Availability => Status.Availability;

    public string StatusDetail => Status.Detail;

    /// <summary>The status per SPEC-PHASE6 §11.7 (registry and process list only, cached for <see cref="SapOptions.StatusCacheTime"/>).</summary>
    public SapStatus Status
    {
        get
        {
            lock (_statusGate)
            {
                var now = Environment.TickCount64;
                if (_status is { } cached && now - cached.At < Options.StatusCacheTime.TotalMilliseconds)
                {
                    return cached.Status;
                }

                var status = ComputeStatus();
                _status = (status, now);
                return status;
            }
        }
    }

    /// <summary>Stuck STA workers over all lanes (watchdog, tests).</summary>
    public int AbandonedWorkers => _pool.IsValueCreated ? _pool.Value.AbandonedWorkers : 0;

    /// <summary>Whether the STA lane of a process is open (tests).</summary>
    public bool HasLane(int processId) => _pool.IsValueCreated && _pool.Value.HasLane(WorkerLane.ForProcess(processId));

    /// <summary>Whether any lane was ever created (explicit-only test).</summary>
    public bool PoolCreated => _pool.IsValueCreated;

    public int CleanupIdleLanes(TimeSpan idleFor) => _pool.IsValueCreated ? _pool.Value.CleanupIdle(idleFor) : 0;

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => SapVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => string.Equals(hostTech, "uia", StringComparison.OrdinalIgnoreCase);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    /// <summary>
    /// Whether a window is a SAP GUI session window (claim <c>supplement</c> without stitching, <c>sap</c> in <c>alternateTechs</c>):
    /// window class and process image only – never a COM call (invariant 26).
    /// </summary>
    public bool Claims(long window, int processId, string className) =>
        Options.Enabled && window != 0 && processId != 0 && processId != _ownProcessId &&
        Options.WindowClasses.Contains(className, StringComparer.OrdinalIgnoreCase) &&
        ProcessName(processId) is { } image && Options.ProcessImages.Contains(image, StringComparer.OrdinalIgnoreCase);

    // ---- Selector engine ----

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (context is not SapNode node || !Options.Enabled)
        {
            return FindResult.Empty;
        }

        if (node.IsDriverRoot)
        {
            return combinator == Combinator.Child
                ? await EntryRootsAsync(SapWindows(), cancellationToken).ConfigureAwait(false)
                : await FindInWindowsAsync(SapWindows(), segment, cancellationToken).ConfigureAwait(false);
        }

        var handle = node.Handle;
        try
        {
            return await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
            {
                var (_, calibration) = lane.WindowContext(handle);
                return lane.Find(handle, segment, combinator, calibration);
            }, Options.SearchTimeout, optional: node.IsEntryRoot, cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return FindResult.Empty; // a context that vanished (or another screen) has no candidates
        }
        catch (SapBusyException ex)
        {
            return new FindResult([], [ex.Message], []);
        }
        catch (TimeoutException) when (node.IsEntryRoot)
        {
            return new FindResult([], [NotResponding(handle.Window, handle.ProcessId)], []);
        }
    }

    /// <summary>
    /// Entry roots below a UIA host (SPEC-PHASE3 §4.2): the window object of the host's own SAP window; the desktop as host gives
    /// those of all SAP windows (only for <c>&gt;&gt;</c>). A host that is no SAP window has none (no COM call).
    /// </summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!Options.Enabled || host.NativeWindow == 0 || _platform.Describe(host.NativeWindow) is not { } facts)
        {
            return FindResult.Empty;
        }

        if (facts.ClassName == DesktopClass)
        {
            return combinator == Combinator.Child ? FindResult.Empty : await EntryRootsAsync(SapWindows(), cancellationToken).ConfigureAwait(false);
        }

        return Claims(host.NativeWindow, facts.ProcessId, facts.ClassName)
            ? await EntryRootsAsync([new TopLevelWindow((nint)host.NativeWindow, facts.ProcessId)], cancellationToken).ConfigureAwait(false)
            : FindResult.Empty;
    }

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var sap = node as SapNode ?? throw new ArgumentException($"Not a sap node: {node.GetType().Name}.", nameof(node));
        return await GetPathAsync(sap.Handle, cancellationToken).ConfigureAwait(false);
    }

    // ---- Inspection ----

    /// <summary>Path from the driver root: root, window object, …, element.</summary>
    public async Task<IReadOnlyList<SapNode>> GetPathAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [Root];
        }

        var path = await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
        {
            var (_, calibration) = lane.WindowContext(handle);
            return lane.PathOf(handle, calibration);
        }, Options.CallTimeout, optional: false, cancellationToken).ConfigureAwait(false);
        return [Root, .. path];
    }

    public async Task<IReadOnlyList<SapNode>> GetChildrenAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return (await EntryRootsAsync(SapWindows(), cancellationToken).ConfigureAwait(false)).Candidates.Cast<SapNode>().ToArray();
        }

        return await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
        {
            var (_, calibration) = lane.WindowContext(handle);
            return lane.ChildrenOf(handle, calibration);
        }, Options.CallTimeout, optional: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A fresh snapshot of the element; <see cref="ElementStaleException"/> if it is gone or the screen changed.</summary>
    public async Task<SapNode> DescribeAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return Root;
        }

        return await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
        {
            var (_, calibration) = lane.WindowContext(handle);
            return lane.DescribeHandle(handle, calibration);
        }, Options.CallTimeout, optional: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SapProperty>> GetPropertiesAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [new("Tech", TechName, SapPropertyKind.String), new("Role", Root.Role, SapPropertyKind.String), new("Status", StatusDetail, SapPropertyKind.String)];
        }

        return await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
        {
            var (_, calibration) = lane.WindowContext(handle);
            return lane.Properties(handle, calibration);
        }, Options.CallTimeout, optional: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The element and its subtree in one lane call (snapshots); never the text of a password field.</summary>
    public async Task<SapSubtree> GetSubtreeAsync(SapHandle handle, bool includeOffscreen, int maxNodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            var root = new SapSubtreeNode(Root);
            foreach (var window in await GetChildrenAsync(handle, cancellationToken).ConfigureAwait(false))
            {
                root.Children.Add((await GetSubtreeAsync(window.Handle, includeOffscreen, maxNodes, cancellationToken).ConfigureAwait(false)).Root);
            }

            return new SapSubtree(root, false);
        }

        return await OnLaneAsync(handle.ProcessId, handle.Window, lane =>
        {
            var (_, calibration) = lane.WindowContext(handle);
            return lane.Subtree(handle, calibration, includeOffscreen, maxNodes);
        }, Options.SearchTimeout, optional: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The element at a physical point (descent by rectangles below the SAP window there); <c>null</c> if it is no SAP window.</summary>
    public async Task<SapNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (!Options.Enabled)
        {
            return null;
        }

        var window = _platform.RootWindowAt(x, y);
        if (window == 0 || _platform.Describe(window) is not { } facts || !Claims(window, facts.ProcessId, facts.ClassName))
        {
            return null;
        }

        try
        {
            return await OnLaneAsync(facts.ProcessId, window, lane =>
                lane.WindowOf(window, null) is { } entry ? lane.HitTest(entry, x, y) : null, Options.HitTestTimeout, optional: false, cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return null; // the window closed meanwhile
        }
    }

    /// <summary>The window object of a SAP window (entry root); none for other windows (no COM call then).</summary>
    public async Task<IReadOnlyList<SapNode>> GetEntryRootsAsync(long window, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || _platform.Describe(window) is not { } facts || !Claims(window, facts.ProcessId, facts.ClassName))
        {
            return [];
        }

        return (await EntryRootsAsync([new TopLevelWindow((nint)window, facts.ProcessId)], cancellationToken).ConfigureAwait(false)).Candidates.Cast<SapNode>().ToArray();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_pool.IsValueCreated)
        {
            _pool.Value.Dispose(); // every worker releases its apartment's references on its own thread
        }
    }

    // ---- Status ----

    private SapStatus ComputeStatus()
    {
        if (!Options.Enabled)
        {
            return new SapStatus(DriverAvailability.Unavailable("The sap driver is disabled (drivers.sap.enabled: false)."),
                "disabled in config.json (drivers.sap.enabled: false)", true);
        }

        try
        {
            if (!Options.TestProfile && !_environment.IsInstalled())
            {
                return Unavailable("SAP GUI for Windows is not installed");
            }

            var processes = _environment.RunningProcesses(Options.ProcessImages);
            if (processes.Count == 0)
            {
                return Unavailable(Options.TestProfile ? $"SAP Logon is not running (test profile: {string.Join(", ", Options.ProcessImages)})" : "SAP Logon is not running");
            }

            var settings = Options.TestProfile ? new SapScriptingSettings(1, false, false) : _environment.ReadScriptingSettings();
            if (settings.UserScripting == 0)
            {
                return Unavailable("SAP GUI scripting is disabled on this client (SAP GUI Options → Accessibility & Scripting → Scripting → Enable scripting)");
            }

            var detail = $"SAP GUI scripting: {processes.Count.ToString(CultureInfo.InvariantCulture)} SAP process(es); used only explicitly (sap::)";
            if (settings.WarnOnAttach || settings.WarnOnConnection)
            {
                detail += "; SAP GUI asks the user on first access (WarnOnAttach/WarnOnConnection)";
            }

            if (Options.TestProfile)
            {
                detail += $"; test profile (ROT name {string.Join(", ", Options.RotNames)})";
            }

            return new SapStatus(DriverAvailability.Ready, detail, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unavailable($"SAP GUI status could not be read: {ex.Message}");
        }

        static SapStatus Unavailable(string reason) => new(DriverAvailability.Unavailable(reason), reason, false);
    }

    // ---- Lanes ----

    private WorkerPool<SapContext> CreatePool()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new WorkerPool<SapContext>(
            () => new SapContext(_factory, Diagnostics),
            "Uix.SapWorker",
            new WorkerPoolOptions(
                new WorkerDispatcherOptions(Options.SearchTimeout > Options.CallTimeout ? Options.SearchTimeout : Options.CallTimeout, Options.MaxStuckWorkersPerLane),
                Options.MaxProcessLanes,
                Options.LaneIdleTimeout,
                CleanupInterval: TimeSpan.FromMilliseconds(Math.Max(1000, Options.LaneIdleTimeout.TotalMilliseconds / 4)),
                Apartment: ApartmentState.STA,
                LazyDesktopLane: true));
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the STA lane of the SAP process. A window that does not answer <c>WM_NULL</c> fails fast with
    /// <see cref="TimeoutException"/> (checked off the lane); a call that hangs anyway is abandoned by the watchdog.
    /// </summary>
    private async Task<T> OnLaneAsync<T>(int processId, long window, Func<LaneCall, T> work, TimeSpan timeout, bool optional, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await PingAsync(window, cancellationToken).ConfigureAwait(false);
        var lane = WorkerLane.ForProcess(processId);
        return await _pool.Value.InvokeAsync(lane, ctx => RunOnLane(ctx, lane, processId, work, cancellationToken), timeout, cancellationToken, optional)
            .ConfigureAwait(false);
    }

    private T RunOnLane<T>(SapContext ctx, WorkerLane lane, int processId, Func<LaneCall, T> work, CancellationToken cancellationToken, SapActionGrant? grant = null)
    {
        ctx.Lane ??= lane;
        using var call = new SapCall(ctx, Diagnostics, cancellationToken, grant);
        try
        {
            return work(new LaneCall(call, this, processId));
        }
        catch (SapComException ex)
        {
            if (SapErrors.IsGone(ex.HResult32))
            {
                ctx.ForgetApplication(); // SAP GUI (or its scripting engine) went away: find it again next time
            }

            throw SapErrors.ToException(ex);
        }
        catch (SapEngineNotFoundException ex)
        {
            throw new ElementStaleException(ex.Message);
        }
    }

    private async Task PingAsync(long window, CancellationToken cancellationToken)
    {
        if (window == 0)
        {
            return;
        }

        var response = await Task.Run(() => _platform.Ping(window, Options.PingTimeout), cancellationToken).ConfigureAwait(false);
        if (response == WindowResponse.NotResponding)
        {
            throw new TimeoutException($"The SAP window 0x{window:X} does not respond to messages (hung SAP GUI).");
        }

        if (response == WindowResponse.Gone)
        {
            throw new ElementStaleException("The SAP window was closed. Query the tree again.");
        }
    }

    /// <summary>Visible top-level SAP windows (claims: class and image), in z-order.</summary>
    private IReadOnlyList<TopLevelWindow> SapWindows() =>
        _platform.TopLevelWindows()
            .Where(w => w.ProcessId != 0 && w.ProcessId != _ownProcessId && _platform.Describe(w.Handle) is { } facts && Claims(w.Handle, facts.ProcessId, facts.ClassName))
            .ToArray();

    /// <summary>
    /// One lane call per SAP process for the given windows (hung windows are skipped first, without blocking the lane);
    /// <paramref name="work"/> gets the readable SAP windows among them (busy sessions and server-disabled connections are skipped).
    /// </summary>
    private async Task<(List<T> Results, List<string> Skipped)> PerProcessAsync<T>(
        IReadOnlyList<TopLevelWindow> windows, Func<LaneCall, SapWindowEntry, T> work, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var groups = windows.GroupBy(w => w.ProcessId).ToArray();
        var results = new List<T>[groups.Length];
        var skipped = new List<string>[groups.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, groups.Length), new ParallelOptions { CancellationToken = cancellationToken }, async (i, token) =>
        {
            var group = groups[i];
            var notes = skipped[i] = [];
            results[i] = [];
            var live = new List<long>();
            foreach (var window in group)
            {
                try
                {
                    await PingAsync(window.Handle, token).ConfigureAwait(false);
                    live.Add(window.Handle);
                }
                catch (TimeoutException)
                {
                    notes.Add(NotResponding(window.Handle, group.Key));
                }
                catch (ElementStaleException)
                {
                    // closed meanwhile
                }
            }

            if (live.Count == 0)
            {
                return;
            }

            try
            {
                var lane = WorkerLane.ForProcess(group.Key);
                var (found, laneNotes) = await _pool.Value.InvokeAsync(lane, ctx => RunOnLane(ctx, lane, group.Key, call =>
                {
                    var laneSkipped = new List<string>();
                    var output = new List<T>();
                    foreach (var entry in call.Windows(laneSkipped).Where(w => live.Contains(w.Hwnd)).OrderBy(w => live.IndexOf(w.Hwnd)))
                    {
                        try
                        {
                            output.Add(work(call, entry));
                        }
                        catch (SapBusyException ex)
                        {
                            laneSkipped.Add(ex.Message);
                        }
                        catch (ElementStaleException)
                        {
                            // this window closed or changed meanwhile
                        }
                    }

                    return (output, laneSkipped);
                }, token), timeout, token, failFastIfBusy: true).ConfigureAwait(false);
                results[i].AddRange(found);
                notes.AddRange(laneNotes);
            }
            catch (TimeoutException ex)
            {
                notes.Add(ex is SapBusyException ? ex.Message : NotResponding(group.First().Handle, group.Key));
            }
            catch (ElementStaleException ex)
            {
                notes.Add($"{ProcessLabel(group.Key)}: {ex.Message}");
            }
            catch (ElementAccessDeniedException ex)
            {
                notes.Add($"{ProcessLabel(group.Key)}: {ex.Message}");
            }
        }).ConfigureAwait(false);

        // In window z-order (the first window of each process decides the process order).
        return (results.SelectMany(r => r).ToList(), skipped.SelectMany(s => s).ToList());
    }

    private async Task<FindResult> EntryRootsAsync(IReadOnlyList<TopLevelWindow> windows, CancellationToken cancellationToken)
    {
        var (roots, skipped) = await PerProcessAsync(windows, (lane, entry) =>
            lane.Describe(entry.Window, lane.HandleOf(entry, entry.WindowId), lane.Calibration(entry.Hwnd, entry.Window)), Options.CallTimeout, cancellationToken)
            .ConfigureAwait(false);
        return new FindResult(roots.Cast<INode>().ToArray(), skipped, roots.Select(_ => -1).ToArray());
    }

    private async Task<FindResult> FindInWindowsAsync(IReadOnlyList<TopLevelWindow> windows, Segment segment, CancellationToken cancellationToken)
    {
        var (results, skipped) = await PerProcessAsync(windows, (lane, entry) =>
        {
            var handle = lane.HandleOf(entry, entry.WindowId);
            return lane.Find(handle, segment, Combinator.Descendant, lane.Calibration(entry.Hwnd, entry.Window));
        }, Options.SearchTimeout, cancellationToken).ConfigureAwait(false);

        var candidates = new List<INode>();
        var containers = new List<int>();
        foreach (var found in results)
        {
            skipped.AddRange(found.Skipped);
            var offset = candidates.Count;
            candidates.AddRange(found.Candidates);
            containers.AddRange(found.Containers!.Select(i => i < 0 ? -1 : i + offset));
        }

        return new FindResult(candidates, skipped, containers);
    }

    private string NotResponding(long window, int processId) => $"SAP window 0x{window:X} ({ProcessLabel(processId)}) does not respond (sap)";

    private string ProcessLabel(int processId) => ProcessName(processId) ?? "pid " + processId.ToString(CultureInfo.InvariantCulture);

    internal string? ProcessName(int processId)
    {
        if (_processNames.Count > 1024)
        {
            _processNames.Clear();
        }

        return _processNames.GetOrAdd(processId, _platform.ImageName);
    }
}
