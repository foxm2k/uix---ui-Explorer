using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;

namespace Uix.Driver.Msaa;

/// <summary>
/// One work item on an STA lane: the apartment, the temporary references of the call (released when it ends, on this thread) and
/// per-call caches of window facts. Never leaves the lane thread.
/// </summary>
internal sealed unsafe class MsaaCall : IDisposable
{
    private readonly Dictionary<long, (int ProcessId, string ClassName)> _windows = [];
    private readonly Dictionary<long, bool> _perMonitor = [];
    private readonly Dictionary<(long, MsaaRootKind), bool> _converts = [];

    public MsaaCall(MsaaContext context, CancellationToken cancellationToken)
    {
        Context = context;
        CancellationToken = cancellationToken;
    }

    public MsaaContext Context { get; }

    public ComScope Scope { get; } = new();

    public CancellationToken CancellationToken { get; }

    /// <summary>Owning process and class of a window (cached for the call); (0, "") if it is gone.</summary>
    public (int ProcessId, string ClassName) Window(long window)
    {
        if (!_windows.TryGetValue(window, out var facts))
        {
            facts = WindowProbe.Describe((nint)window) ?? (0, "");
            _windows[window] = facts;
        }

        return facts;
    }

    /// <summary>
    /// Whether the window's coordinates are physical pixels already (per-monitor DPI aware). Servers of DPI-unaware or
    /// system-aware windows report logical coordinates, which are converted (CLAUDE.md invariant 7).
    /// </summary>
    public bool IsPerMonitorAware(long window)
    {
        if (!_perMonitor.TryGetValue(window, out var aware))
        {
            var context = PInvoke.GetWindowDpiAwarenessContext(new HWND((nint)window));
            aware = context == default || PInvoke.GetAwarenessFromDpiAwarenessContext(context) == DPI_AWARENESS.DPI_AWARENESS_PER_MONITOR_AWARE;
            _perMonitor[window] = aware;
        }

        return aware;
    }

    /// <summary>
    /// Whether objects below this root of the window report logical coordinates that must be converted. Only for windows that are
    /// not per-monitor aware, and only if the server answers in logical pixels: oleacc's standard proxies (the window object, the
    /// client of controls without their own <c>WM_GETOBJECT</c>) run in the daemon's per-monitor-aware thread and report physical
    /// pixels already (review S16). Calibrated once per call against the root object's own rectangle.
    /// </summary>
    public bool Converts(long window, MsaaRootKind root)
    {
        if (IsPerMonitorAware(window))
        {
            return false;
        }

        if (!_converts.TryGetValue((window, root), out var converts))
        {
            converts = Calibrate(window, root);
            _converts[(window, root)] = converts;
        }

        return converts;
    }

    public System.Drawing.Point ToPhysical(long window, MsaaRootKind root, int x, int y)
    {
        var point = new System.Drawing.Point(x, y);
        if (Converts(window, root))
        {
            PInvoke.LogicalToPhysicalPointForPerMonitorDPI(new HWND((nint)window), ref point);
        }

        return point;
    }

    public System.Drawing.Point ToLogical(long window, MsaaRootKind root, int x, int y)
    {
        var point = new System.Drawing.Point(x, y);
        if (Converts(window, root))
        {
            PInvoke.PhysicalToLogicalPointForPerMonitorDPI(new HWND((nint)window), ref point);
        }

        return point;
    }

    /// <summary>
    /// The decision of <see cref="Converts"/> (pure): a root that reports the physical rectangle the daemon sees (within 2 px) is an
    /// in-process proxy or a DPI-aware server → no conversion; anything else (logical pixels of a DPI-unaware server) → conversion,
    /// the rule for windows that are not per-monitor aware.
    /// </summary>
    internal static bool ReportsLogical(System.Drawing.Rectangle reported, System.Drawing.Rectangle physical) =>
        !(Math.Abs(reported.Left - physical.Left) <= 2 && Math.Abs(reported.Top - physical.Top) <= 2 &&
          Math.Abs(reported.Right - physical.Right) <= 2 && Math.Abs(reported.Bottom - physical.Bottom) <= 2);

    private bool Calibrate(long window, MsaaRootKind root)
    {
        var hwnd = new HWND((nint)window);
        RECT rect;
        if (root == MsaaRootKind.Client)
        {
            if (!PInvoke.GetClientRect(hwnd, out rect))
            {
                return true;
            }

            var origin = new System.Drawing.Point(0, 0);
            PInvoke.ClientToScreen(hwnd, ref origin);
            rect = new RECT(origin.X, origin.Y, origin.X + rect.right, origin.Y + rect.bottom);
        }
        else if (!PInvoke.GetWindowRect(hwnd, out rect))
        {
            return true;
        }

        var physical = System.Drawing.Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
        if (AccessibleCalls.FromWindow(window, root == MsaaRootKind.Client ? MsaaIds.ObjIdClient : MsaaIds.ObjIdWindow, out var obj) < 0 || obj is null)
        {
            return true;
        }

        Scope.Own(obj);
        if (AccessibleCalls.GetLocation(obj, 0, out var l, out var t, out var w, out var h) != AccessibleCalls.SOk)
        {
            return true;
        }

        return ReportsLogical(new System.Drawing.Rectangle(l, t, w, h), physical);
    }

    public void ThrowIfCancelled() => CancellationToken.ThrowIfCancellationRequested();

    public void Dispose() => Scope.Dispose();
}
