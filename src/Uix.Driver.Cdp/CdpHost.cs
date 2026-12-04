using System.Net;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Cdp;

/// <summary>A Chromium render widget as the driver sees it (see <see cref="ChromiumRenderWidget"/>).</summary>
public sealed record RenderWidgetInfo(long Handle, int ProcessId, long AttachWindow, bool Visible, NodeBounds Viewport);

/// <summary>A listening TCP socket on a loopback address.</summary>
public sealed record LoopbackListener(int Port, int ProcessId);

/// <summary>
/// Everything the CDP driver needs from the machine: windows, sockets, HTTP and WebSocket connections. Production:
/// <see cref="WindowsCdpHost"/> (plain Win32, never UI Automation, never a call into a target's UI thread); tests: fakes.
/// </summary>
public interface ICdpHost
{
    /// <summary>All Chromium render widgets on the desktop.</summary>
    IReadOnlyList<RenderWidgetInfo> RenderWidgets();

    /// <summary>Render widgets that are <paramref name="window"/> or lie below it.</summary>
    IReadOnlyList<RenderWidgetInfo> RenderWidgetsBelow(long window);

    bool IsSelfOrDescendant(long window, long ancestor);

    /// <summary>Window rectangle in physical pixels, <c>null</c> if gone.</summary>
    NodeBounds? WindowBounds(long window);

    /// <summary>The deepest window at a physical point (overlays skipped), 0 = none.</summary>
    long WindowAt(int x, int y);

    /// <summary>The top-level window of a window (<c>GA_ROOT</c>), 0 if it is gone (actions: whose process decides, SPEC-PHASE4 §3.5).</summary>
    long RootWindow(long window);

    /// <summary>Process of the top-level window at a physical point, 0 = none (hardware input: who receives the click).</summary>
    int RootProcessAt(int x, int y);

    /// <summary>Process that owns a window, 0 if it is gone.</summary>
    int ProcessOfWindow(long window);

    /// <summary>Listening sockets bound to loopback addresses.</summary>
    IReadOnlyList<LoopbackListener> LoopbackListeners();

    string? ProcessName(int processId);

    /// <summary>Body of a loopback HTTP GET, or <c>null</c> on any failure or timeout.</summary>
    Task<string?> HttpGetAsync(Uri uri, TimeSpan timeout, CancellationToken cancellationToken);

    Task<ICdpTransport> ConnectAsync(Uri webSocketUrl, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Text of a file, <c>null</c> if it does not exist or cannot be read.</summary>
    string? ReadFile(string path);
}

/// <summary>The real machine.</summary>
public sealed class WindowsCdpHost : ICdpHost, IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) });

    public IReadOnlyList<RenderWidgetInfo> RenderWidgets() => ChromiumWindows.RenderWidgets().Select(ToInfo).ToArray();

    public IReadOnlyList<RenderWidgetInfo> RenderWidgetsBelow(long window) => ChromiumWindows.RenderWidgetsBelow((nint)window).Select(ToInfo).ToArray();

    public bool IsSelfOrDescendant(long window, long ancestor) => ChromiumWindows.IsSelfOrDescendant((nint)window, (nint)ancestor);

    public NodeBounds? WindowBounds(long window) => ChromiumWindows.WindowBounds((nint)window) is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null;

    public long WindowAt(int x, int y) => WindowProbe.WindowAt(x, y);

    public long RootWindow(long window) => WindowProbe.RootOf((nint)window);

    public int RootProcessAt(int x, int y) => WindowProbe.ProcessIdsAt(x, y).Root;

    public int ProcessOfWindow(long window) => WindowProbe.ProcessIdOf((nint)window);

    public IReadOnlyList<LoopbackListener> LoopbackListeners() =>
        TcpListeners.All().Where(l => l.IsLoopback).Select(l => new LoopbackListener(l.Port, l.ProcessId)).Distinct().ToArray();

    public string? ProcessName(int processId) => ProcessImage.TryGetImageName(processId);

    public async Task<string?> HttpGetAsync(Uri uri, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme != "http" || !CdpEndpoint.IsLoopbackHost(uri.Host))
        {
            return null; // loopback only (invariant 13)
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            using var response = await _http.GetAsync(uri, cts.Token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false) : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Any local server may listen there (odd charsets, resets, shutdown): "no DevTools endpoint", never an error.
            return null;
        }
    }

    public async Task<ICdpTransport> ConnectAsync(Uri webSocketUrl, TimeSpan timeout, CancellationToken cancellationToken) =>
        await WebSocketCdpTransport.ConnectAsync(webSocketUrl, timeout, cancellationToken).ConfigureAwait(false);

    public string? ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    private static RenderWidgetInfo ToInfo(ChromiumRenderWidget w) =>
        new(w.Handle, w.ProcessId, w.AttachWindow, w.Visible, new NodeBounds(w.Client.X, w.Client.Y, w.Client.Width, w.Client.Height));
}
