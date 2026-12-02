using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Win32;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Msaa;

public enum MsaaPropertyKind
{
    String,
    Int,
    Bool,
    Rect,
}

/// <summary>One row of <c>element.properties</c> for an MSAA element.</summary>
public sealed record MsaaProperty(string Name, string? Value, MsaaPropertyKind Kind);

/// <summary>
/// MSAA/IAccessible2 driver (SPEC-PHASE3 §7, ARCHITECTURE §6.4, §14.5). Reads <c>IAccessible</c> through oleacc and IA2 through
/// <c>IServiceProvider</c> on per-process STA lanes that pump messages (CLAUDE.md invariant 3), never on a caller's thread.
/// Read-only: only getters are called (invariant 8).
/// <list type="bullet">
/// <item>Elements are full objects and simple elements (<c>ChildId ≠ CHILDID_SELF</c>); both are nodes.</item>
/// <item>Identity: IA2 <c>uniqueID</c> within its window, else the structural path from the nearest HWND (window + child id for
/// simple elements); see <see cref="MsaaPath"/>.</item>
/// <item>Entry roots are the client objects of windows (<c>OBJID_CLIENT</c>). MSAA never stitches into UIA trees and never claims
/// the picker; it is used explicitly (<c>msaa::</c>, <c>--tech msaa</c>), and every window of another process is marked as
/// MSAA-capable (<c>alternateTechs</c>).</item>
/// <item>Handles (<see cref="MsaaHandle"/>) keep their COM reference in the apartment of their lane and give it back there
/// (invariant 15); a lane is not closed while registered elements use it.</item>
/// </list>
/// Failures surface as <see cref="ElementStaleException"/>, <see cref="ElementAccessDeniedException"/> or
/// <see cref="TimeoutException"/> (hung window, watchdog), never as raw COM errors.
/// </summary>
public sealed partial class MsaaDriver : IDriver, IDisposable
{
    public const string TechName = "msaa";

    /// <summary>Window class of the desktop window: never claimed, a host of it means "all top-level windows".</summary>
    public const string DesktopClass = "#32769";

    private const string Ia2ProxyKey = @"Interface\{E89F726E-C4F4-4c19-BB19-B647D7FA8478}\ProxyStubClsid32";

    private static readonly MsaaRootKind[] s_rootKinds = [MsaaRootKind.Client, MsaaRootKind.Window];

    private readonly Lazy<WorkerPool<MsaaContext>> _pool;
    private readonly ConcurrentDictionary<int, string?> _processNames = new();
    private readonly Lazy<bool> _ia2Registered = new(IsIa2ProxyRegistered);
    private readonly int _ownProcessId = Environment.ProcessId;
    private int _disposed;

    public MsaaDriver(MsaaOptions? options = null)
    {
        Options = options ?? new MsaaOptions();
        _pool = new Lazy<WorkerPool<MsaaContext>>(CreatePool, LazyThreadSafetyMode.ExecutionAndPublication);
        Root = new MsaaNode(null, MsaaHandle.DriverRoot);
    }

    public MsaaOptions Options { get; }

    /// <summary>Reference and apartment counters (leak and thread checks).</summary>
    public MsaaDiagnostics Diagnostics { get; } = new();

    public string Tech => TechName;

    public DriverVocabulary Vocabulary => MsaaVocabulary.Vocabulary;

    public GeneratorProfile Generation => MsaaVocabulary.Generation;

    /// <summary>The driver root: its children are the client objects of the visible top-level windows.</summary>
    public MsaaNode Root { get; }

    public DriverAvailability Availability =>
        Options.Enabled ? DriverAvailability.Ready : DriverAvailability.Unavailable("The msaa driver is disabled (drivers.msaa.enabled: false).");

    /// <summary>For <c>driverStatus.detail</c>: whether IA2 is available (its proxy is registered), otherwise plain MSAA.</summary>
    public string StatusDetail =>
        !Options.Enabled ? "disabled in config.json (drivers.msaa.enabled: false)"
        : _ia2Registered.Value ? "MSAA ready; IAccessible2 proxy registered (ia2comproxy.dll)"
        : "MSAA ready; IAccessible2 proxy not registered – plain MSAA only";

    /// <summary>Stuck STA workers over all lanes (watchdog, tests).</summary>
    public int AbandonedWorkers => _pool.IsValueCreated ? _pool.Value.AbandonedWorkers : 0;

    /// <summary>Whether the STA lane of a process is open (tests).</summary>
    public bool HasLane(int processId) => _pool.IsValueCreated && _pool.Value.HasLane(WorkerLane.ForProcess(processId));

    /// <summary>Closes lanes idle for <paramref name="idleFor"/> that no registered element uses (also run by a timer).</summary>
    public int CleanupIdleLanes(TimeSpan idleFor) => _pool.IsValueCreated ? _pool.Value.CleanupIdle(idleFor) : 0;

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => MsaaVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => string.Equals(hostTech, "uia", StringComparison.OrdinalIgnoreCase);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    // ---- Selector engine ----

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (context is not MsaaNode node || !Options.Enabled)
        {
            return FindResult.Empty;
        }

        if (node.IsDriverRoot)
        {
            return await FindInWindowsAsync(TopLevelWindows(), segment, combinator, cancellationToken).ConfigureAwait(false);
        }

        var handle = node.Handle;
        try
        {
            return await OnLaneAsync(
                handle.ProcessId, handle.Path!.Window, call => Find(call, handle, segment, combinator), Options.SearchTimeout, optional: node.IsEntryRoot,
                cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return FindResult.Empty; // a context that vanished has no candidates
        }
        catch (TimeoutException) when (node.IsEntryRoot)
        {
            return new FindResult([], [NotResponding(handle.Path!.Window, handle.ProcessId)], []);
        }
    }

    /// <summary>
    /// Entry roots below a UIA host (SPEC-PHASE3 §4.2): the client object of the host's own window, for <c>&gt;</c> and
    /// <c>&gt;&gt;</c> alike (child windows are part of its MSAA tree). A host without a window has none; the desktop window as
    /// host gives the client objects of all top-level windows (only for <c>&gt;&gt;</c>).
    /// </summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!Options.Enabled || host.NativeWindow == 0 || WindowProbe.Describe((nint)host.NativeWindow) is not { } facts || facts.ProcessId == _ownProcessId)
        {
            return FindResult.Empty;
        }

        if (facts.ClassName == DesktopClass)
        {
            return combinator == Combinator.Child ? FindResult.Empty : await EntryRootsAsync(TopLevelWindows(), cancellationToken).ConfigureAwait(false);
        }

        return await EntryRootsAsync([new TopLevelWindow((nint)host.NativeWindow, facts.ProcessId)], cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var msaa = node as MsaaNode ?? throw new ArgumentException($"Not an msaa node: {node.GetType().Name}.", nameof(node));
        return await GetPathCoreAsync(msaa.Handle, bind: false, cancellationToken).ConfigureAwait(false);
    }

    // ---- Inspection (tree, properties, hit test, claims); handles come from the element registry and are bound ----

    /// <summary>Path from the driver root: root, root object of the element's window, …, element (the given handle).</summary>
    public async Task<IReadOnlyList<MsaaNode>> GetPathAsync(MsaaHandle handle, CancellationToken cancellationToken) =>
        await GetPathCoreAsync(handle, bind: true, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<MsaaNode>> GetChildrenAsync(MsaaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            var roots = await EntryRootsAsync(TopLevelWindows(), cancellationToken).ConfigureAwait(false);
            return roots.Candidates.Cast<MsaaNode>().ToArray();
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => Children(call, handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>A fresh snapshot of the element; <see cref="ElementStaleException"/> if it is gone or another element took its place.</summary>
    public async Task<MsaaNode> DescribeAsync(MsaaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return Root;
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => new MsaaNode(Describe(call, handle, bind: true).Info, handle), Options.CallTimeout,
            optional: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MsaaProperty>> GetPropertiesAsync(MsaaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [new("Tech", TechName, MsaaPropertyKind.String), new("Role", Root.Role, MsaaPropertyKind.String)];
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => Properties(call, handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The element at a physical point (<c>accHitTest</c> from the client object of the deepest window there, down to the deepest
    /// addressable object or simple element); <c>null</c> if there is none (no window, own process, desktop).
    /// </summary>
    public async Task<MsaaNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (!Options.Enabled)
        {
            return null;
        }

        var window = (long)WindowProbe.WindowAt(x, y);
        if (window == 0 || WindowProbe.Describe((nint)window) is not { } facts || facts.ProcessId == _ownProcessId || facts.ClassName == DesktopClass)
        {
            return null;
        }

        try
        {
            return await OnLaneAsync(facts.ProcessId, window, call => HitTest(call, window, x, y), Options.HitTestTimeout, optional: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return null; // the window closed meanwhile
        }
    }

    /// <summary>The client object of a window (entry root), for stitching; MSAA does not stitch, so this is only used explicitly.</summary>
    public async Task<IReadOnlyList<MsaaNode>> GetEntryRootsAsync(long window, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || WindowProbe.Describe((nint)window) is not { } facts || facts.ProcessId == _ownProcessId)
        {
            return [];
        }

        var roots = await EntryRootsAsync([new TopLevelWindow((nint)window, facts.ProcessId)], cancellationToken).ConfigureAwait(false);
        return roots.Candidates.Cast<MsaaNode>().ToArray();
    }

    /// <summary>
    /// Whether MSAA can inspect a window (claim <c>supplement</c> without stitching, so the window gets <c>alternateTechs</c>): every
    /// live window of another process except the desktop. Pure Win32 facts, no COM call.
    /// </summary>
    public bool Claims(long window, int processId, string className) =>
        Options.Enabled && window != 0 && processId != 0 && processId != _ownProcessId && className != DesktopClass;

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

    // ---- Releasing handles ----

    /// <summary>Posts a drain of queued releases to the lane of <paramref name="owner"/> (any thread, never blocks).</summary>
    internal void WakeForRelease(MsaaContext owner)
    {
        if (Volatile.Read(ref _disposed) != 0 || owner.IsDisposed || owner.Lane is not { } lane || !_pool.IsValueCreated)
        {
            return;
        }

        var pool = _pool.Value;
        if (!pool.HasLane(lane) || !owner.TryBeginWake())
        {
            return; // no lane: its worker ended and released everything; a wake already pending drains this one too
                    // (a lane closing right now is never re-created for a drain: existingLaneOnly)
        }

        _ = DrainAsync(pool, lane, owner);
    }

    private async Task DrainAsync(WorkerPool<MsaaContext> pool, WorkerLane lane, MsaaContext owner)
    {
        try
        {
            await pool.InvokeAsync(lane, ctx =>
            {
                owner.EndWake();
                ctx.DrainReleases();
                return 0;
            }, Options.CallTimeout, CancellationToken.None, failFastIfBusy: true, existingLaneOnly: true).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // busy or shut down: the next call on the lane drains, and closing the lane releases everything on its thread
        }
        finally
        {
            owner.EndWake();
        }
    }

    // ---- Lanes ----

    private WorkerPool<MsaaContext> CreatePool()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new WorkerPool<MsaaContext>(
            () => new MsaaContext(Diagnostics),
            "Uix.MsaaWorker",
            new WorkerPoolOptions(
                // The watchdog budget of the lane covers the longest call (searches): a call queued behind a long but healthy
                // search must not abandon it (review S16); every call passes its own, shorter timeout anyway.
                new WorkerDispatcherOptions(Options.SearchTimeout > Options.CallTimeout ? Options.SearchTimeout : Options.CallTimeout, Options.MaxStuckWorkersPerLane),
                Options.MaxProcessLanes,
                Options.LaneIdleTimeout,
                CleanupInterval: TimeSpan.FromMilliseconds(Math.Max(1000, Options.LaneIdleTimeout.TotalMilliseconds / 4)),
                Apartment: ApartmentState.STA,
                LazyDesktopLane: true),
            keepAlive: ctx => ctx.KeepAlive);
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the STA lane of the process. A window that does not answer <c>WM_NULL</c> fails fast with
    /// <see cref="TimeoutException"/> (checked off the lane); a call that hangs anyway is abandoned by the watchdog.
    /// </summary>
    private async Task<T> OnLaneAsync<T>(int processId, long window, Func<MsaaCall, T> work, TimeSpan timeout, bool optional, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (window != 0)
        {
            var response = await Task.Run(() => WindowProbe.Ping((nint)window, Options.PingTimeout), cancellationToken).ConfigureAwait(false);
            if (response == WindowResponse.NotResponding)
            {
                throw new TimeoutException($"The window 0x{window:X} does not respond to messages (hung application).");
            }

            if (response == WindowResponse.Gone)
            {
                throw new ElementStaleException("The window of the MSAA element was closed. Query the tree again.");
            }
        }

        var lane = WorkerLane.ForProcess(processId);
        return await _pool.Value.InvokeAsync(lane, ctx =>
        {
            ctx.Lane ??= lane;
            ctx.DrainReleases();
            using var call = new MsaaCall(ctx, cancellationToken);
            try
            {
                return work(call);
            }
            catch (MsaaComException ex)
            {
                throw MsaaErrors.ToException(ex.HResult32, "call");
            }
        }, timeout, cancellationToken, optional).ConfigureAwait(false);
    }

    private IReadOnlyList<TopLevelWindow> TopLevelWindows() =>
        WindowProbe.TopLevelWindows().Where(w => w.ProcessId != 0 && w.ProcessId != _ownProcessId).ToArray();

    /// <summary>Runs one call per window (at most <see cref="MsaaOptions.MaxParallelWindows"/> at once); hung windows are skipped.</summary>
    private async Task<(T?[] Results, List<string> Skipped)> PerWindowAsync<T>(
        IReadOnlyList<TopLevelWindow> windows, Func<MsaaCall, long, T> work, TimeSpan timeout, CancellationToken cancellationToken)
        where T : class
    {
        var results = new T?[windows.Count];
        var skipped = new ConcurrentBag<(int Index, string Text)>();
        await Parallel.ForEachAsync(
            Enumerable.Range(0, windows.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Options.MaxParallelWindows), CancellationToken = cancellationToken },
            async (i, token) =>
            {
                var window = windows[i];
                try
                {
                    results[i] = await OnLaneAsync(window.ProcessId, window.Handle, call => work(call, window.Handle), timeout, optional: true, token)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    skipped.Add((i, NotResponding(window.Handle, window.ProcessId)));
                }
                catch (Exception ex) when (ex is ElementStaleException or ElementAccessDeniedException)
                {
                    // closed meanwhile, or protected by UIPI: not part of the result
                }
            }).ConfigureAwait(false);
        return (results, skipped.OrderBy(s => s.Index).Select(s => s.Text).ToList());
    }

    private async Task<FindResult> EntryRootsAsync(IReadOnlyList<TopLevelWindow> windows, CancellationToken cancellationToken)
    {
        var (results, skipped) = await PerWindowAsync(windows, EntryRoot, Options.CallTimeout, cancellationToken).ConfigureAwait(false);
        var roots = results.Where(r => r is not null).Cast<INode>().ToArray();
        return new FindResult(roots, skipped, roots.Select(_ => -1).ToArray());
    }

    private async Task<FindResult> FindInWindowsAsync(IReadOnlyList<TopLevelWindow> windows, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        if (combinator == Combinator.Child)
        {
            return await EntryRootsAsync(windows, cancellationToken).ConfigureAwait(false);
        }

        var (results, skipped) = await PerWindowAsync(windows, (call, window) => SearchWindow(call, window, segment), Options.SearchTimeout, cancellationToken)
            .ConfigureAwait(false);

        var candidates = new List<INode>();
        var containers = new List<int>();
        foreach (var found in results)
        {
            if (found is null)
            {
                continue;
            }

            skipped.AddRange(found.Skipped);
            var offset = candidates.Count;
            candidates.AddRange(found.Candidates);
            containers.AddRange(found.Containers!.Select(i => i < 0 ? -1 : i + offset));
        }

        return new FindResult(candidates, skipped, containers);
    }

    private string NotResponding(long window, int processId) =>
        $"window 0x{window:X} ({ProcessName(processId) ?? "pid " + processId.ToString(CultureInfo.InvariantCulture)}) does not respond (msaa)";

    internal string? ProcessName(int processId)
    {
        if (_processNames.Count > 1024)
        {
            _processNames.Clear(); // process ids are reused; keep the cache small and fresh
        }

        return _processNames.GetOrAdd(processId, ProcessImage.TryGetImageName);
    }

    private static bool IsIa2ProxyRegistered()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(Ia2ProxyKey);
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<MsaaNode>> GetPathCoreAsync(MsaaHandle handle, bool bind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [Root];
        }

        return await OnLaneAsync(handle.ProcessId, handle.Path!.Window, call => PathOf(call, handle, bind), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }
}
