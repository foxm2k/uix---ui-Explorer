using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Uix.Client;
using Uix.Inspector.Bridge;
using Uix.Inspector.DevBridge;

namespace Uix.Inspector;

/// <summary>
/// The shell window: a WebView2 that hosts the React frontend and a dumb bridge to the daemon pipe. The shell never
/// interprets JSON-RPC; it only opens/closes pipes on the page's request and relays lines (ARCHITECTURE §10).
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly InspectorOptions _options;
    private readonly IInspectorLog _log;
    private readonly WebView2 _webView = new();
    private readonly TextBlock _message = new()
    {
        Margin = new Thickness(24),
        TextWrapping = TextWrapping.Wrap,
        FontSize = 14,
        Visibility = Visibility.Collapsed,
    };

    private WebViewBridgeHost? _bridge;
    private DevWebSocketServer? _devServer;

    public MainWindow(InspectorOptions options, IInspectorLog log)
    {
        _options = options;
        _log = log;
        Title = options.DevWebSocket ? "Uix Inspector (dev)" : "Uix Inspector";
        Width = 1200;
        Height = 800;
        var root = new Grid();
        root.Children.Add(_webView);
        root.Children.Add(_message);
        Content = root;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            _log.Error($"startup failed: {ex}");
            ShowMessage($"The Inspector could not start: {ex.Message}");
        }
    }

    private async Task InitializeAsync()
    {
        if (!_options.DevWebSocket && !File.Exists(Path.Combine(_options.WebRoot, "index.html")))
        {
            ShowMessage(
                $"The frontend is missing ({_options.WebRoot}\\index.html).\n\n" +
                "Build it with: npm --prefix src/inspector-web run build (dotnet build does this automatically).");
            return;
        }

        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: InspectorShell.UserDataFolder);
            await _webView.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The Microsoft Edge WebView2 Runtime is not installed. Install it from https://developer.microsoft.com/microsoft-edge/webview2/ and start the Inspector again.");
            return;
        }

        var core = _webView.CoreWebView2;
        var settings = core.Settings;
        settings.IsWebMessageEnabled = true;
        settings.AreHostObjectsAllowed = false;
        settings.IsStatusBarEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = _options.DevWebSocket;
#endif
        settings.AreDefaultContextMenusEnabled = settings.AreDevToolsEnabled;

        _bridge = new WebViewBridgeHost(new WebViewChannel(core, Dispatcher, _log, BringToFront), ConnectDaemonAsync, _log);
        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += (_, args) =>
        {
            // No pop-ups or external windows from the page.
            args.Handled = true;
            _log.Warn($"blocked a new window for {args.Uri}");
        };
        core.ProcessFailed += OnProcessFailed;

        if (_options.DevWebSocket)
        {
            _devServer = new DevWebSocketServer(_options.DevWebSocketPort, _options.PageOrigin, ConnectDaemonAsync, _log);
            _devServer.Start();
            var page = _devServer.PageUri(_options.DevUrl);
            _log.Info($"dev mode: open {page} in a browser (or use this window); the Vite dev server must run (npm --prefix src/inspector-web run dev)");
            Title = $"Uix Inspector (dev · bridge {_devServer.BridgeUri})";
            core.Navigate(page.ToString());
        }
        else
        {
            // ES modules and the CSP work like on a real https origin; file:// would break both.
            core.SetVirtualHostNameToFolderMapping(InspectorShell.AppHost, _options.WebRoot, CoreWebView2HostResourceAccessKind.Deny);
            core.Navigate(InspectorShell.AppStartUri.ToString());
        }
    }

    private async Task<DaemonLink> ConnectDaemonAsync(bool autoStart, CancellationToken cancellationToken)
    {
        var options = new UixClientOptions
        {
            ClientName = "uix-inspector",
            PipeName = _options.PipeName,
            AutoStart = autoStart && !_options.NoAutoStart,
            DaemonExecutablePath = _options.DaemonPath
                ?? DaemonLocator.Find(AppContext.BaseDirectory)
                ?? DaemonLocator.Candidates(AppContext.BaseDirectory)[0],
            Status = _log.Info,
        };
        var connection = await DaemonConnection.ConnectAsync(options, cancellationToken).ConfigureAwait(false);
        return new DaemonLink(connection.Stream, connection.DaemonWasStarted);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var bridge = _bridge;
        if (bridge is null)
        {
            return;
        }

        if (!InspectorShell.IsSameOrigin(e.Source, _options.PageOrigin))
        {
            _log.Warn($"ignored a web message from {e.Source}");
            return;
        }

        string? line;
        try
        {
            line = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            line = null; // not a string: a control object
        }

        try
        {
            if (line is not null)
            {
                await bridge.OnLineAsync(line);
            }
            else
            {
                await bridge.OnControlAsync(e.WebMessageAsJson);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"bridge: handling a web message failed: {ex}");
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!InspectorShell.IsSameOrigin(e.Uri, _options.PageOrigin))
        {
            e.Cancel = true;
            _log.Warn($"blocked navigation to {e.Uri}");
            return;
        }

        // A reload or HMR full reload: the old page's pipe must go (the daemon ends a picker it owned).
        _ = _bridge?.ResetAsync("page navigation");
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _log.Error($"WebView2 process failed: {e.ProcessFailedKind} ({e.Reason})");
        _ = _bridge?.ResetAsync($"WebView2 {e.ProcessFailedKind}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _webView.CoreWebView2?.Reload();
        }
        else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            ShowMessage("The WebView2 browser process exited. Restart the Inspector.");
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        var bridge = _bridge;
        var devServer = _devServer;
        _bridge = null;
        _devServer = null;

        // Best effort: close the pipes now so the daemon sees the Inspector go right away (process exit would, too).
        var cleanup = Task.Run(async () =>
        {
            if (bridge is not null)
            {
                await bridge.DisposeAsync().ConfigureAwait(false);
            }

            if (devServer is not null)
            {
                await devServer.DisposeAsync().ConfigureAwait(false);
            }
        });
        if (!cleanup.Wait(TimeSpan.FromSeconds(2)))
        {
            _log.Warn("cleanup did not finish within 2 s");
        }

        _webView.Dispose();
    }

    /// <summary>
    /// After a pick the user is in another application; show the Inspector again. Windows only lets the foreground
    /// process take the focus, so the window is raised (restore, briefly topmost) and activated where allowed.
    /// </summary>
    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            // SC_RESTORE returns to the state before minimizing (e.g. maximized), unlike WindowState = Normal.
            SystemCommands.RestoreWindow(this);
        }

        Topmost = true;
        Topmost = false;
        Activate();
        _webView.Focus();
    }

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
        _webView.Visibility = Visibility.Collapsed;
    }

    /// <summary>Posts to the page on the UI thread; drops messages once the WebView is gone.</summary>
    private sealed class WebViewChannel(CoreWebView2 core, Dispatcher dispatcher, IInspectorLog log, Action bringToFront) : IWebChannel
    {
        /// <summary>The shell and the WebView2 browser process (which provides the page's UI Automation elements).</summary>
        public IReadOnlyList<int> HostProcessIds { get; } = [Environment.ProcessId, (int)core.BrowserProcessId];

        public Task ActivateAsync() => PostAsync(bringToFront, stillCurrent: null);

        public Task PostLineAsync(string line, Func<bool> stillCurrent) =>
            PostAsync(() => core.PostWebMessageAsString(line), stillCurrent);

        public Task PostControlAsync(string json, Func<bool>? stillCurrent = null) =>
            PostAsync(() => core.PostWebMessageAsJson(json), stillCurrent);

        private async Task PostAsync(Action post, Func<bool>? stillCurrent)
        {
            try
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (stillCurrent is null || stillCurrent())
                    {
                        post();
                    }
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or COMException or TaskCanceledException)
            {
                log.Warn($"bridge: posting to the page failed: {ex.Message}");
            }
        }
    }
}
