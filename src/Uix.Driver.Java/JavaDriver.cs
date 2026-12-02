using System.Collections.Concurrent;
using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Java.Jab;

namespace Uix.Driver.Java;

public enum JavaPropertyKind
{
    String,
    Int,
    Bool,
    Rect,
}

/// <summary>One row of <c>element.properties</c> for a Java element.</summary>
public sealed record JavaProperty(string Name, string? Value, JavaPropertyKind Kind);

/// <summary>
/// Java Access Bridge driver for Swing/AWT (SPEC-PHASE3 §8, ARCHITECTURE §6.4, §14.6). Talks to <c>WindowsAccessBridge-64.dll</c> through
/// <see cref="IJabApi"/> on the bridge's own threads (<see cref="JabBridge"/>: pump thread for <c>Windows_run</c>, one call thread with a
/// 1-s watchdog), never on a caller's thread. Read-only: only getters (invariant 8).
/// <list type="bullet">
/// <item>Entry roots are the root contexts of Java top-level windows (<c>SunAwt*</c> + <c>isJavaWindow</c>); Java claims those
/// windows as <c>primary</c> with stitching, so the picker shows Java elements without a tech.</item>
/// <item>Identity: canonical objects (<see cref="JavaObjectTable"/>, <c>isSameObject</c>); every JNI reference is released on the
/// call thread (invariant 15).</item>
/// <item>The bridge is loaded lazily (first Java window or <c>java::</c>); a missing DLL, a JVM without the bridge or a 32-bit JVM are
/// diagnoses (<see cref="StatusDetail"/>), never failures of the daemon (invariant 14).</item>
/// </list>
/// Failures surface as <see cref="ElementStaleException"/> or <see cref="TimeoutException"/> (busy bridge), never as raw errors.
/// </summary>
public sealed partial class JavaDriver : IDriver, IDisposable
{
    public const string TechName = "java";

    /// <summary>Window class of the desktop window: a host of it means "all top-level windows".</summary>
    public const string DesktopClass = "#32769";

    private readonly IJavaHost _host;
    private readonly IJabProvider _provider;
    private readonly JavaObjectTable _table;
    private readonly Lock _startGate = new();
    private readonly ConcurrentDictionary<int, (long Window, string Text)> _diagnoses = new(); // per process; ends with its window
    private readonly Dictionary<long, (int ProcessId, JavaCalibration Calibration)> _calibrations = []; // call thread only
    private readonly Lazy<string?> _located;
    private Task<JabBridge?>? _starting;
    private string? _loadError;
    private int _disposed;

    public JavaDriver(JavaOptions? options = null, IJavaHost? host = null)
    {
        Options = options ?? new JavaOptions();
        _host = host ?? new WindowsJavaHost();
        _provider = Options.Provider ?? new NativeJabProvider();
        _table = new JavaObjectTable(Options);
        _located = new Lazy<string?>(_provider.Locate, LazyThreadSafetyMode.ExecutionAndPublication);
        Root = new JavaNode(null, JavaHandle.DriverRoot);
    }

    /// <summary>Busy/recovered bridge, diagnoses of Java windows that cannot be inspected (daemon log).</summary>
    public event Action<string>? Log;

    public JavaOptions Options { get; }

    public JavaDiagnostics Diagnostics { get; } = new();

    public string Tech => TechName;

    public DriverVocabulary Vocabulary => JavaVocabulary.Vocabulary;

    public GeneratorProfile Generation => JavaVocabulary.Generation;

    /// <summary>The driver root: its children are the root contexts of the Java top-level windows.</summary>
    public JavaNode Root { get; }

    /// <summary>Whether the bridge was loaded and started (only on first use).</summary>
    public bool IsStarted => _starting is { IsCompletedSuccessfully: true, Result: not null };

    /// <summary>Canonical objects known right now (tests).</summary>
    internal JavaObjectTable Objects => _table;

    internal JabBridge? Bridge => _starting is { IsCompletedSuccessfully: true } t ? t.Result : null;

    public DriverAvailability Availability =>
        !Options.Enabled ? DriverAvailability.Unavailable("The java driver is disabled (drivers.java.enabled: false).")
        : _located.Value is null ? DriverAvailability.Unavailable(MissingBridge)
        : Volatile.Read(ref _loadError) is { } error ? DriverAvailability.Unavailable($"The Java Access Bridge could not be started: {error}")
        : DriverAvailability.Ready;

    /// <summary>For <c>driverStatus.detail</c>: where the bridge is, whether it runs, the per-user switch and current diagnoses.</summary>
    public string StatusDetail
    {
        get
        {
            if (!Options.Enabled)
            {
                return "disabled in config.json (drivers.java.enabled: false)";
            }

            if (Availability is { IsReady: false, Reason: { } reason })
            {
                return reason;
            }

            var parts = new List<string>
            {
                $"Java Access Bridge {_located.Value} ({(IsStarted ? "running" : "starts with the first Java window")})",
            };
            if (Bridge?.Busy is { } busy)
            {
                parts.Add(busy);
            }

            if (!Options.IsEnabledForAllJvms())
            {
                parts.Add("not enabled for all JVMs (jabswitch): Java applications are only visible if they start with " +
                    "-Djavax.accessibility.assistive_technologies=com.sun.java.accessibility.AccessBridge, or after `jabswitch -enable` " +
                    "(Uix never runs it)");
            }

            foreach (var (pid, diagnosis) in _diagnoses.OrderBy(d => d.Key).ToArray())
            {
                if (_host.Describe(diagnosis.Window) is not { } facts || facts.ProcessId != pid)
                {
                    _diagnoses.TryRemove(pid, out _); // the window is gone (closed, process ended, handle reused)
                }
                else if (parts.Count < 6)
                {
                    parts.Add(diagnosis.Text);
                }
            }

            return string.Join("; ", parts);
        }
    }

    private static string MissingBridge =>
        $"{NativeJabProvider.DllName} not found (looked in System32 and the bin folders of JAVA_HOME and the registered JDKs/JREs) – " +
        "install a 64-bit Java 8+ runtime; Uix does not ship the Access Bridge";

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => JavaVocabulary.Check(segment);

    public bool CanAttachTo(string hostTech) => string.Equals(hostTech, "uia", StringComparison.OrdinalIgnoreCase);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    // ---- Selector engine ----

    public ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken) =>
        FindAsync(context, segment, combinator, [], cancellationToken);

    public async ValueTask<FindResult> FindAsync(
        INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (context is not JavaNode node || !Availability.IsReady)
        {
            return FindResult.Empty;
        }

        var virtualName = JavaVocabulary.NeedsVirtualName(segment, keys);
        if (node.IsDriverRoot)
        {
            return await FindInWindowsAsync(JavaWindows(), segment, combinator, virtualName, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await RunAsync(TargetOf(node.Handle), s => Find(s, node.Handle, segment, combinator, virtualName), Options.SearchTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return FindResult.Empty; // a context that vanished has no candidates
        }
        catch (TimeoutException ex)
        {
            return new FindResult([], [Skipped(ex)], []);
        }
    }

    /// <summary>
    /// Entry roots below a UIA host (SPEC-PHASE3 §4.2): the root context of the host's own window if it is a Java top-level window
    /// (for <c>&gt;</c> and <c>&gt;&gt;</c>); the desktop window as host gives all Java windows (only <c>&gt;&gt;</c>). Hosts without a
    /// Java window never start the bridge.
    /// </summary>
    public async ValueTask<FindResult> AttachAsync(INode host, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!Availability.IsReady || host.NativeWindow == 0 || _host.Describe(host.NativeWindow) is not { } facts)
        {
            return FindResult.Empty;
        }

        IReadOnlyList<JavaWindowFacts> windows = facts.ClassName == DesktopClass
            ? combinator == Combinator.Child ? [] : JavaWindows()
            : facts is { IsAwt: true, IsTopLevel: true } ? [facts] : [];
        return windows.Count == 0 ? FindResult.Empty : await EntryRootsAsync(windows, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        var java = node as JavaNode ?? throw new ArgumentException($"Not a java node: {node.GetType().Name}.", nameof(node));
        return await GetPathAsync(java.Handle, cancellationToken).ConfigureAwait(false);
    }

    // ---- Inspection (tree, properties, hit test, claims) ----

    /// <summary>Path from the driver root: root, root context of the window, …, element.</summary>
    public async Task<IReadOnlyList<JavaNode>> GetPathAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return handle.IsDriverRoot
            ? [Root]
            : await RunAsync(TargetOf(handle), s => PathOf(s, handle), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JavaNode>> GetChildrenAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return (await EntryRootsAsync(JavaWindows(), cancellationToken).ConfigureAwait(false)).Candidates.Cast<JavaNode>().ToArray();
        }

        return await RunAsync(TargetOf(handle), s => Children(s, handle), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A fresh snapshot (with <c>vname</c>); <see cref="ElementStaleException"/> if the element is gone or was released.</summary>
    public async Task<JavaNode> DescribeAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return handle.IsDriverRoot
            ? Root
            : await RunAsync(TargetOf(handle), s => Describe(s, handle), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JavaProperty>> GetPropertiesAsync(JavaHandle handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsDriverRoot)
        {
            return [new("Tech", TechName, JavaPropertyKind.String), new("Role", Root.Role, JavaPropertyKind.String)];
        }

        return await RunAsync(TargetOf(handle), s => Properties(s, handle), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The deepest Java element at a physical point (<c>getAccessibleContextAt</c> from the root context of the Java top-level window
    /// there), or <c>null</c> (no Java window, bridge not ready).
    /// </summary>
    public async Task<JavaNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (!Availability.IsReady || _host.Describe(_host.RootOf(_host.WindowAt(x, y))) is not { IsAwt: true, IsTopLevel: true } facts)
        {
            return null;
        }

        return await WithHandshakeAsync(facts, s => HitTest(s, facts, x, y), Options.HitTestTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The root context of a Java top-level window (stitched below its UIA element).</summary>
    public async Task<IReadOnlyList<JavaNode>> GetEntryRootsAsync(long window, CancellationToken cancellationToken)
    {
        if (!Availability.IsReady || _host.Describe(window) is not { IsAwt: true, IsTopLevel: true } facts)
        {
            return [];
        }

        var roots = await EntryRootsAsync([facts], cancellationToken).ConfigureAwait(false);
        if (roots.Skipped.Count > 0)
        {
            throw new TimeoutException(roots.Skipped[0]); // the router logs it once and keeps the window's UIA children
        }

        return roots.Candidates.Cast<JavaNode>().ToArray();
    }

    /// <summary>
    /// Whether Java owns a window (SPEC-PHASE3 §3.2: claim <c>primary</c> with stitching): an AWT top-level window (<c>SunAwt*</c>) the
    /// bridge knows (<c>isJavaWindow</c>). Other windows are answered from Win32 facts alone (no bridge start). Right after the start
    /// the bridge is asked again for up to <see cref="JavaOptions.HandshakeTimeout"/> (JVMs answer its hello within ~30 ms). An AWT
    /// window the bridge does not know gets a diagnosis instead (bridge not enabled in that JVM, 32-bit JVM).
    /// </summary>
    public async Task<bool> ClaimsAsync(long window, CancellationToken cancellationToken)
    {
        if (!Options.Enabled || _host.Describe(window) is not { IsAwt: true, IsTopLevel: true } facts)
        {
            return false;
        }

        if (!Availability.IsReady || await BridgeAsync(cancellationToken).ConfigureAwait(false) is not { } bridge)
        {
            Diagnose(facts, $"Java window 0x{window:X} ({ProcessLabel(facts.ProcessId)}) cannot be inspected: {Availability.Reason}");
            return false;
        }

        while (true)
        {
            if (await bridge.InvokeAsync(TargetOf(facts), s => s.IsJavaWindow(window), Options.CallTimeout, cancellationToken).ConfigureAwait(false))
            {
                _diagnoses.TryRemove(facts.ProcessId, out _);
                return true;
            }

            if (Environment.TickCount64 - bridge.StartedAt >= Options.HandshakeTimeout.TotalMilliseconds)
            {
                break;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        DiagnoseUnknown(facts);
        return false;
    }

    /// <summary>Runs a maintenance pass now (releases objects whose delay has passed); tests.</summary>
    internal async Task SweepAsync(CancellationToken cancellationToken)
    {
        if (Bridge is { } bridge)
        {
            await bridge.InvokeAsync("a release", s => _table.Sweep(s, all: false), Options.CallTimeout, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Task<JabBridge?>? starting;
        lock (_startGate)
        {
            starting = _starting;
        }

        if (starting is { IsCompleted: false })
        {
            // Disposed while the bridge starts: dispose it once it is up (its threads would live on otherwise).
            _ = starting.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return;
        }

        Bridge?.Dispose(); // the call thread releases every reference before it ends
    }

    // ---- Bridge ----

    private async Task<JabBridge?> BridgeAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Task<JabBridge?> starting;
        lock (_startGate)
        {
            starting = _starting ??= StartBridgeAsync();
        }

        return await starting.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<JabBridge?> StartBridgeAsync()
    {
        if (_located.Value is not { } path)
        {
            return null;
        }

        try
        {
            var api = _provider.Load(path);
            var bridge = await JabBridge.StartAsync(api, Options, Diagnostics, Maintain).ConfigureAwait(false);
            bridge.Log += message => Log?.Invoke(message);
            Log?.Invoke($"Java Access Bridge started ({api.Source})");
            return bridge;
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _loadError, ex is JabLoadException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
            Log?.Invoke($"Java Access Bridge could not be started: {_loadError}");
            return null;
        }
    }

    private void Maintain(JabSession session, bool final)
    {
        _table.Settle();
        _table.Sweep(session, final);
    }

    /// <summary>Runs <paramref name="work"/> on the bridge's call thread.</summary>
    private async Task<T> RunAsync<T>(string target, Func<JabSession, T> work, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var bridge = await BridgeAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new TimeoutException($"The Java Access Bridge is not available: {Availability.Reason}");
        return await bridge.InvokeAsync(target, work, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Work on a Java window that answers <c>null</c> while the window is not (yet) known to the bridge: right after the bridge started,
    /// running JVMs answer its hello within ~30 ms (probe §14.3), so it is asked again for up to
    /// <see cref="JavaOptions.HandshakeTimeout"/> after the start; later a <c>null</c> stands.
    /// </summary>
    private async Task<T?> WithHandshakeAsync<T>(JavaWindowFacts window, Func<JabSession, T?> work, TimeSpan timeout, CancellationToken cancellationToken)
        where T : class
    {
        while (true)
        {
            var result = await RunAsync(TargetOf(window), work, timeout, cancellationToken).ConfigureAwait(false);
            if (result is not null || Bridge is not { } bridge ||
                Environment.TickCount64 - bridge.StartedAt >= Options.HandshakeTimeout.TotalMilliseconds)
            {
                return result;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }
    }

    private IReadOnlyList<JavaWindowFacts> JavaWindows() =>
        _host.TopLevelWindows().Select(_host.Describe).Where(f => f is { IsAwt: true, IsTopLevel: true }).Cast<JavaWindowFacts>().ToArray();

    /// <summary>The root contexts of Java windows, one job per window; a busy bridge skips the window (<c>PartialResult</c>).</summary>
    private async Task<FindResult> EntryRootsAsync(IReadOnlyList<JavaWindowFacts> windows, CancellationToken cancellationToken)
    {
        var roots = new List<INode>();
        var skipped = new List<string>();
        foreach (var window in windows)
        {
            try
            {
                if (await WithHandshakeAsync(window, s => EntryRoot(s, window), Options.CallTimeout, cancellationToken).ConfigureAwait(false) is { } root)
                {
                    roots.Add(root);
                    _diagnoses.TryRemove(window.ProcessId, out _);
                }
                else if (_host.Describe(window.Handle) is not null)
                {
                    DiagnoseUnknown(window); // a java:: selector on a JVM without the bridge explains itself in driverStatus
                }
            }
            catch (TimeoutException ex)
            {
                skipped.Add(Skipped(ex));
            }
            catch (ElementStaleException)
            {
                // closed meanwhile
            }
        }

        return new FindResult(roots, skipped, roots.Select(_ => -1).ToArray());
    }

    private async Task<FindResult> FindInWindowsAsync(
        IReadOnlyList<JavaWindowFacts> windows, Segment segment, Combinator combinator, bool virtualName, CancellationToken cancellationToken)
    {
        if (combinator == Combinator.Child)
        {
            return await EntryRootsAsync(windows, cancellationToken).ConfigureAwait(false);
        }

        var candidates = new List<INode>();
        var containers = new List<int>();
        var skipped = new List<string>();
        foreach (var window in windows)
        {
            try
            {
                var found = await WithHandshakeAsync(window, s => EntryRoot(s, window) is { } root
                    ? Find(s, root.Handle, segment, Combinator.Descendant, virtualName)
                    : null, Options.SearchTimeout, cancellationToken).ConfigureAwait(false);
                if (found is null)
                {
                    if (_host.Describe(window.Handle) is not null)
                    {
                        DiagnoseUnknown(window);
                    }

                    continue;
                }

                _diagnoses.TryRemove(window.ProcessId, out _);
                var offset = candidates.Count;
                candidates.AddRange(found.Candidates);
                containers.AddRange((found.Containers ?? found.Candidates.Select(_ => -1).ToArray()).Select(i => i < 0 ? -1 : i + offset));
                skipped.AddRange(found.Skipped);
            }
            catch (TimeoutException ex)
            {
                skipped.Add(Skipped(ex));
            }
            catch (ElementStaleException)
            {
                // closed meanwhile
            }
        }

        return new FindResult(candidates, skipped, containers);
    }

    /// <summary>An AWT window the bridge does not know: 32-bit JVM or a JVM without the bridge (SPEC-PHASE3 §8, AK-J2).</summary>
    private void DiagnoseUnknown(JavaWindowFacts facts) =>
        Diagnose(facts, _host.Is32Bit(facts.ProcessId) == true
            ? $"{ProcessLabel(facts.ProcessId)}: 32-bit Java is not supported in Phase 3 (the 64-bit Access Bridge cannot reach it); " +
              "use a 64-bit JVM"
            : $"{ProcessLabel(facts.ProcessId)}: the Access Bridge is not enabled in this JVM – start it with " +
              "-Djavax.accessibility.assistive_technologies=com.sun.java.accessibility.AccessBridge or enable it for all JVMs with " +
              "`jabswitch -enable`");

    private void Diagnose(JavaWindowFacts facts, string diagnosis)
    {
        var known = _diagnoses.TryGetValue(facts.ProcessId, out var previous) && previous.Text == diagnosis;
        _diagnoses[facts.ProcessId] = (facts.Handle, diagnosis);
        if (!known)
        {
            Log?.Invoke(diagnosis);
        }
    }

    private string ProcessLabel(int processId) =>
        $"{_host.ProcessName(processId) ?? "process"} (pid {processId.ToString(CultureInfo.InvariantCulture)})";

    private string TargetOf(JavaWindowFacts window) => $"Java window 0x{window.Handle:X} ({ProcessLabel(window.ProcessId)})";

    private string TargetOf(JavaHandle handle) =>
        handle.Object is { } known ? $"Java window 0x{known.Window:X} ({ProcessLabel(handle.ProcessId)})" : "the Java driver root";

    private static string Skipped(TimeoutException ex) => $"java: {ex.Message}";
}
