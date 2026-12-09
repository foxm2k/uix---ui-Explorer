using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Client;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Cdp;
using Uix.Driver.Uia;
using Uix.Driver.Web.Actions;
using Uix.Platform.Windows;
using Uix.Protocol.Bridge;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests.Desktop;

internal static class Paths
{
    public static string Root { get; } = FindRoot();

    public static string Pivot { get; } =
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";

    public static string UixExe => Path.Combine(Root, "artifacts", "bin", "Uix.Cli", Pivot, "uix.exe");

    public static string TestExtension => Path.Combine(Root, "artifacts", "browser-extension", "test");

    /// <summary>Newest Playwright Chromium (P-W1: loads <c>--load-extension</c>), <c>null</c> if there is none.</summary>
    public static string? Chromium { get; } = FindChromium();

    private static string? FindChromium()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright");
        if (!Directory.Exists(root))
        {
            return null;
        }

        return Directory.GetDirectories(root, "chromium-*")
            .Select(d => (Dir: d, Build: int.TryParse(Path.GetFileName(d)["chromium-".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : -1))
            .Where(d => d.Build >= 0)
            .OrderByDescending(d => d.Build)
            .Select(d => Path.Combine(d.Dir, "chrome-win64", "chrome.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
    }
}

/// <summary>
/// A private Playwright Chromium with the test build of the extension and the Web TestApp (S28 E2E, SPEC-PHASE6 §13): the native host
/// is installed by <c>uix ext install</c> into a private app hive and a temp folder (never HKCU), started per connection by the
/// loopback <see cref="TestBridge"/> and connected to the bridge pipe of an in-process web driver. The router (UIA + web) runs in an
/// in-process daemon with a client; a CDP driver bound to exactly this browser's debugging port gives the comparison values.
/// Never touches the user's browsers or profiles.
/// </summary>
public abstract class ExtensionFixture : IAsyncLifetime
{
    private readonly string _clientPipe = $"uix.test.web.{Guid.NewGuid():N}";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"uix-web-{Guid.NewGuid():N}");
    private readonly ConcurrentDictionary<string, string> _hostEnvironment = new(StringComparer.OrdinalIgnoreCase);
    private DaemonServer? _server;
    private Task? _run;
    private int _disposed;

    internal WebTestServer Server { get; } = new();

    internal EdgeSession? Browser { get; private set; }

    internal TestBridge? Bridge { get; private set; }

    internal UiaDriver Uia { get; } = new();

    internal WebDriver Web { get; private set; } = null!;

    internal CdpDriver Cdp { get; private set; } = null!;

    /// <summary>UIA host, web and CDP for in-process selector comparisons (the daemon's router has no CDP).</summary>
    internal DriverRegistry Drivers { get; private set; } = null!;

    internal string BridgePipe => BridgeInfo.PipeName(_clientPipe);

    /// <summary>The in-process daemon's client pipe (S29b: <c>uix.exe --pipe</c>, Python <c>UIX_PIPE</c>, <c>uix mcp --pipe</c>).</summary>
    internal string ClientPipe => _clientPipe;

    internal string HostLog => Path.Combine(_temp, "native-host.log");

    /// <summary>The browser window of the test page (title = page title).</summary>
    public virtual string Window => "window[process=\"chrome.exe\", name^=\"Uix Web TestApp\"]";

    /// <summary>The action policy of the in-process daemon (S29a); <c>null</c> = read-only daemon.</summary>
    internal ActionPolicy? Policy { get; private set; }

    internal string AuditPath => Path.Combine(_temp, "actions.log");

    /// <summary>Lines the in-process daemon logged (S29a: typed text must never appear).</summary>
    internal ListLog Log { get; } = new();

    /// <summary>The browser that loads the test extension: Playwright-Chromium (P-W1), <c>null</c> = skip.</summary>
    private protected virtual string? BrowserExe => Paths.Chromium;

    private protected virtual EdgeLaunch Launch(string chromium, string extension) =>
        new(["about:blank"], App: false, Exe: chromium, Extra: [$"--load-extension={extension}", $"--disable-extensions-except={extension}"]);

    /// <summary>The page the harness navigates to through DevTools (fixtures with <see cref="EdgeLaunch.DevTools"/>).</summary>
    private protected virtual string StartPage => "index.html";

    /// <summary>The daemon's action policy (S29a); the default fixtures are read-only.</summary>
    private protected virtual ActionPolicy? CreatePolicy(string chromium) => null;

    /// <summary>Whether the daemon captures the real screen (S29b: <c>page.annotatedScreenshot</c>, <c>uix screenshot --annotate</c>).</summary>
    private protected virtual bool CapturesScreen => false;

    /// <summary>Selectors (relative to <see cref="Window"/>) that show the page is ready for UIA and for the extension.</summary>
    private protected virtual (string Uia, string Web) Ready => (" >> *[aid=\"cancel\"]", " >> web::button[attr.id=\"oop-btn\"]");

    /// <summary>Whether this fixture starts at all (the hardware fixture only with <c>UIX_TEST_INPUT=1</c>).</summary>
    private protected virtual bool Enabled => true;

    /// <summary>Called before the daemon is composed (the hardware fixture starts its Win32 UI thread here).</summary>
    private protected virtual Task PrepareAsync() => Task.CompletedTask;

    /// <summary>The executors of a daemon with a policy: semantic web actions only, no hardware executor.</summary>
    private protected virtual IActionExecutors CreateExecutors(ActionRuntime runtime) =>
        new WebOnlyExecutors(new WebActionExecutor(Web, runtime.Policy.AllowsOrigin));

    /// <summary>Disposes what <see cref="PrepareAsync"/> created; runs after the daemon and the browser are gone.</summary>
    private protected virtual void DisposeExtras()
    {
    }

    public async ValueTask InitializeAsync()
    {
        if (!Enabled || BrowserExe is null || !File.Exists(Path.Combine(Paths.TestExtension, "manifest.json")))
        {
            return;
        }

        try
        {
            await StartAsync();
        }
        catch
        {
            await DisposeAsync(); // xUnit does not dispose a fixture whose initialization failed
            throw;
        }
    }

    private async Task StartAsync()
    {
        Directory.CreateDirectory(_temp);

        // 1. Native host: installed like `uix ext install` does it, but into a private hive and folder, allowing the test id.
        var root = Path.Combine(_temp, "uix");
        var install = await RunAsync(Paths.UixExe, "ext", "install", "--browser", "chromium", "--extension-id", BridgeInfo.TestExtensionId,
            "--registry-hive", Path.Combine(_temp, "hive.dat"), "--root", root);
        if (install.ExitCode != 0)
        {
            throw new InvalidOperationException($"uix ext install failed ({install.ExitCode}): {install.Output}");
        }

        var hostExe = Directory.GetFiles(Path.Combine(root, "native-host"), "Uix.NativeHost.exe", SearchOption.AllDirectories).Single();

        // 2. Web driver with its bridge pipe (the native host checks that the pipe's server is this test host).
        Policy = CreatePolicy(BrowserExe!);
        Web = new WebDriver(WebOptionsFor(Policy));
        Web.StartBridge(BridgePipe);
        _hostEnvironment["UIX_PIPE"] = _clientPipe;
        _hostEnvironment["UIX_NATIVE_HOST_TRUSTED_SERVER"] = Environment.ProcessPath!;
        _hostEnvironment["UIX_NATIVE_HOST_LOG"] = HostLog;
        Bridge = new TestBridge(hostExe, _hostEnvironment);

        // 3. A private copy of the test build that knows the bridge port.
        var extension = Path.Combine(_temp, "extension");
        CopyDirectory(Paths.TestExtension, extension);
        await File.WriteAllTextAsync(Path.Combine(extension, "test-bridge.json"), JsonSerializer.Serialize(new { port = Bridge.Port }));

        // 4. Chromium (temp profile) – Chromium ignores the start URL (P-W1): navigate through its own debugging port.
        //    Without DevTools (S29a action fixture) the page comes from --app= and there is no CDP comparison driver.
        var launch = Launch(BrowserExe!, extension);
        Browser = EdgeSession.Launch(launch);
        _hostEnvironment["UIX_NATIVE_HOST_BROWSER_PID"] = Browser.ProcessId.ToString(CultureInfo.InvariantCulture);
        if (launch.DevTools)
        {
            Cdp = new CdpDriver(new CdpOptions { AutoDiscover = false, Endpoints = [CdpEndpoint.Loopback(Browser.Port)] });
            Drivers = new DriverRegistry([new UiaSelectorDriver(Uia), Web, Cdp], "uia");
            await NavigateAsync(Server.Url(StartPage));
        }
        else
        {
            Drivers = new DriverRegistry([new UiaSelectorDriver(Uia), Web], "uia");
        }

        // 5. In-process daemon: UIA host + web driver behind the production router; with a policy also the production action
        //    pipeline for web (guard, waiter, audit) with the real process facts – semantic only, no hardware executor.
        var service = new UiaElementService(Uia, new ElementRegistry(), foreign: [new WebInspectionDriver(Web)], log: Log);
        await PrepareAsync();
        var actions = Policy is null
            ? null
            : new ActionComposition(
                Policy with { Audit = Policy.Audit with { Path = AuditPath }, Flash = false },
                new WindowsActionPlatform(),
                [new WebActionableDriver(Web)],
                CreateExecutors);
        _server = new DaemonServer(
            new DaemonServerOptions(_clientPipe, "9.9.9-test", actions is null ? ["picker", "multitech", "snapshot"] : ["picker", "multitech", "snapshot", "actions"]),
            new FakePickerPlatform(), service, Log, capture: CapturesScreen ? new WindowsScreenCapturePlatform() : null, actions: actions);
        _run = _server.RunAsync(CancellationToken.None);

        await using var client = await ConnectAsync(CancellationToken.None);
        await WaitForAsync(client, Ready.Uia, 1, "UIA");
        await WaitForAsync(client, Ready.Web, 1, "web");
        if (launch.DevTools)
        {
            var cdpOop = await WaitAsync(async () => (await MatchAsync(" >> cdp::button[attr.id=\"oop-btn\"]")).Count == 1, TimeSpan.FromSeconds(30));
            if (!cdpOop)
            {
                throw new InvalidOperationException("The CDP comparison driver does not see the test page.");
            }
        }
    }

    private static WebOptions WebOptionsFor(ActionPolicy? policy) =>
        new() { RequireBrowserAncestor = false, ActionsEnabled = policy is not null && DaemonHost.WebActionsEnabled(policy) };

    private sealed class WebOnlyExecutors(WebActionExecutor web) : IActionExecutors
    {
        public IActionExecutor? Semantic(string tech) => tech == WebDriver.TechName ? web : null;

        public IActionExecutor? Hardware => null;
    }

    private async Task WaitForAsync(UixClient client, string selector, int count, string what)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var result = await client.SelectorValidateAsync(new SelectorValidateParams { Text = Window + selector });
            if (result.Count >= count)
            {
                return;
            }

            if (sw.Elapsed > TimeSpan.FromSeconds(45))
            {
                var log = File.Exists(HostLog) ? await File.ReadAllTextAsync(HostLog) : "(no host log)";
                var windows = await client.SelectorValidateAsync(new SelectorValidateParams { Text = $"window[process=\"{Path.GetFileName(BrowserExe)}\"]" });
                throw new InvalidOperationException(
                    $"{what} not ready: '{selector}' {result.Count} ({string.Join("; ", result.Diagnostics.Select(d => d.Message))}); " +
                    $"browser windows: {string.Join(" | ", windows.Matches.Select(m => m.Name))}; " +
                    $"bridge connections {Bridge?.Connections}, sessions {Web.Sessions.Count}; host log: {log}");
            }

            await Task.Delay(200);
        }
    }

    /// <summary>Matches a selector relative to <see cref="Window"/> in-process (UIA, web and the CDP comparison driver).</summary>
    internal async Task<IReadOnlyList<INode>> MatchAsync(string relative, CancellationToken cancellationToken = default)
    {
        var parsed = Uix.Core.Selectors.SelectorEngine.Analyze(Window + relative, Drivers);
        if (parsed.Ast is null)
        {
            throw new InvalidOperationException(string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        }

        return (await Uix.Core.Selectors.SelectorMatcher.MatchAsync(parsed.Ast, Drivers, null, cancellationToken)).Matches;
    }

    internal static async Task<bool> WaitAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return await condition();
    }

    internal Task<UixClient> ConnectAsync(CancellationToken cancellationToken) => UixClient.ConnectAsync(
        new UixClientOptions { ClientName = "web-desktop", PipeName = _clientPipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, cancellationToken);

    /// <summary>Skips the test without Playwright-Chromium or without a built test extension.</summary>
    internal void RequireBrowser()
    {
        if (Browser is null)
        {
            Assert.Skip(BrowserExe is null
                ? this is ExtensionEdgeActionFixture
                    ? "Microsoft Edge is not installed."
                    : "Playwright-Chromium is not installed (%LOCALAPPDATA%\\ms-playwright\\chromium-*)."
                : "The test build of the extension is missing (artifacts/browser-extension/test; build Uix.NativeHost).");
        }
    }

    // ---- the test harness's own DevTools access (navigation, tabs, service worker) – never used by Uix itself ----

    private static readonly HttpClient s_http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };

    internal async Task<JsonArray> TargetsAsync() =>
        JsonNode.Parse(await s_http.GetStringAsync(new Uri($"{Browser!.Endpoint}/json/list")))!.AsArray();

    /// <summary>Navigates the first page target (or the given one).</summary>
    internal async Task NavigateAsync(string url, string? targetId = null)
    {
        // Right after the start Chromium may not list its first page target yet (seen once in a full desktop run): wait up to 10 s.
        JsonNode? page = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (page is null)
        {
            page = (await TargetsAsync()).FirstOrDefault(t => (string?)t!["type"] == "page" && (targetId is null || (string?)t["id"] == targetId));
            if (page is null)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new InvalidOperationException($"Chromium lists no page target{(targetId is null ? "" : " " + targetId)}.");
                }

                await Task.Delay(100);
            }
        }

        await SendAsync((string)page["webSocketDebuggerUrl"]!, "Page.navigate", new JsonObject { ["url"] = url });
    }

    /// <summary>Opens a new tab with a URL; returns its target id (= tab in Chromium).</summary>
    internal async Task<string> NewTabAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"{Browser!.Endpoint}/json/new?{url}"));
        using var response = await s_http.SendAsync(request);
        return (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id"]!;
    }

    internal async Task CloseTargetAsync(string targetId) => await s_http.GetStringAsync(new Uri($"{Browser!.Endpoint}/json/close/{targetId}"));

    /// <summary>Activates a tab (brings it to front in its window).</summary>
    internal async Task ActivateAsync(string targetId) => await s_http.GetStringAsync(new Uri($"{Browser!.Endpoint}/json/activate/{targetId}"));

    /// <summary>Sends one DevTools command to a target; <paramref name="wait"/> false = do not wait for the answer (hang tests).</summary>
    internal static async Task SendAsync(string webSocketUrl, string method, JsonObject parameters, bool wait = true)
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(webSocketUrl), CancellationToken.None);
        var message = new JsonObject { ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
        await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
        if (!wait)
        {
            await Task.Delay(200);
            socket.Abort();
            return;
        }

        var buffer = new byte[1 << 16];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
            if (text.Contains("\"id\":1", StringComparison.Ordinal))
            {
                break;
            }
        }
    }

    // ---- lifetime ----

    /// <summary>Idempotent: a failed initialization already disposed.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (_server is not null)
            {
                _server.RequestShutdown();
                await _run!.WaitAsync(TimeSpan.FromSeconds(5));
            }

            if (Web is not null)
            {
                await Web.DisposeAsync();
            }

            if (Cdp is not null)
            {
                await Cdp.DisposeAsync();
            }
        }
        finally
        {
            Browser?.Dispose();
            if (Bridge is not null)
            {
                await Bridge.DisposeAsync();
            }

            try
            {
                Uia.Dispose();
            }
            finally
            {
                DisposeExtras();
            }

            Server.Dispose();
            TryDelete(_temp);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>Replaces the web driver by a new one on the same bridge pipe (AK-W4 "daemon restart"); the router keeps the old.</summary>
    internal async Task<WebDriver> RestartWebDriverAsync()
    {
        await Web.DisposeAsync();
        Web = new WebDriver(WebOptionsFor(Policy));
        Web.StartBridge(BridgePipe);
        Drivers = new DriverRegistry([new UiaSelectorDriver(Uia), Web, Cdp], "uia");
        return Web;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string exe, params string[] arguments)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["UIX_PIPE"] = $"uix.test.none.{Guid.NewGuid():N}"; // `ext status` must never reach a session daemon
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        return (process.ExitCode, await output + await error);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private static void TryDelete(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }
}

/// <summary>Scale 1.0, zoom 100 %.</summary>
public sealed class ExtensionAppFixture : ExtensionFixture;

/// <summary>Scale 1.5 (<c>--force-device-scale-factor</c>).</summary>
public sealed class ExtensionScaledFixture : ExtensionFixture
{
    private protected override EdgeLaunch Launch(string chromium, string extension) =>
        base.Launch(chromium, extension) with { Scale = 1.5, Width = 700, Height = 560 };
}

/// <summary>Browser zoom 125 % (profile default zoom).</summary>
public sealed class ExtensionZoomedFixture : ExtensionFixture
{
    private protected override EdgeLaunch Launch(string chromium, string extension) => base.Launch(chromium, extension) with { ZoomPercent = 125 };
}

/// <summary>A browser of its own for the lifecycle tests (service worker stop, navigation, hung tab, restart, browser end).</summary>
public sealed class ExtensionLifecycleFixture : ExtensionFixture;

/// <summary>
/// S29a: the action page with a daemon with web actions. Policy: allowlist = exactly the test browser's executable (full path),
/// <c>techs: ["web"]</c>, semantic only (no hardware executor), <c>allowedOrigins</c> = the two test-server origins of the page and
/// its frames; selectors anchored at the window of the test page.
/// </summary>
public abstract class ExtensionActionFixture : ExtensionFixture
{
    private protected override string StartPage => "actions.html";

    private protected override ActionPolicy CreatePolicy(string browser) => new()
    {
        Enabled = true,
        AllowedProcesses = [ProcessRule.Parse(browser, allowConfirmation: false)],
        Techs = ["web"],
        TechsExplicit = true,
        AllowHardware = false,
        AllowedOrigins = [Server.Origin + "/", Server.OtherOrigin + "/"],
    };

    private protected override (string Uia, string Web) Ready => (" >> *[aid=\"go\"]", " >> web::button[attr.id=\"oop-btn\"]");
}

/// <summary>
/// The action page in Playwright-Chromium (SPEC-PHASE6 §13). The harness navigates through the browser's debugging port (Playwright-
/// Chromium ignores every start URL, also <c>--app=</c>, checked 2026-12-08); Uix itself never uses it.
/// </summary>
public sealed class ExtensionChromiumActionFixture : ExtensionActionFixture
{
    public override string Window => "window[process=\"chrome.exe\", name^=\"Uix Web Actions\"]";
}

/// <summary>
/// The action page in a private Edge <b>without</b> <c>--remote-debugging-port</c> (proof that actions need no DevTools at all): Edge 139
/// loads <c>--load-extension</c> too (P-W1) and opens <c>--app=</c>. Temp profile, never the user's Edge; the extension is the test build
/// with the loopback <see cref="TestBridge"/> (no registry).
/// </summary>
public sealed class ExtensionEdgeActionFixture : ExtensionActionFixture
{
    public override string Window => "window[process=\"msedge.exe\", name^=\"Uix Web Actions\"]";

    private protected override string? BrowserExe => EdgeSession.EdgeExe;

    private protected override EdgeLaunch Launch(string chromium, string extension) =>
        base.Launch(chromium, extension) with { Urls = [Server.Url("actions.html")], App = true, DevTools = false, Height = 820 };
}

/// <summary>
/// S29b: the snapshot page of the Web TestApp in a private Edge without any <c>--remote-debugging-port</c> and a daemon with web actions
/// (the S29a policy: this Edge's executable, <c>techs: ["web"]</c>, semantic only, <c>allowedOrigins</c> = the test server) that
/// captures the real screen – for <c>uix snapshot</c>, <c>uix screenshot --annotate</c>, the CLI actions, Python and <c>uix mcp</c>.
/// </summary>
public sealed class ExtensionEdgeSnapshotFixture : ExtensionActionFixture
{
    public override string Window => "window[process=\"msedge.exe\", name^=\"Uix Web Snapshot\"]";

    private protected override string? BrowserExe => EdgeSession.EdgeExe;

    private protected override bool CapturesScreen => true;

    private protected override EdgeLaunch Launch(string chromium, string extension) =>
        base.Launch(chromium, extension) with { Urls = [Server.Url("snapshot.html")], App = true, DevTools = false, Height = 820 };

    private protected override (string Uia, string Web) Ready => (" >> *[aid=\"forged\"]", " >> web::button[attr.data-testid=\"sh-closed\"]");
}

/// <summary>
/// The action page in a private Edge without DevTools and a daemon that may use <c>SendInput</c> (S31 hardening, the open hardware
/// part of AK-W6): policy = the S29a policy plus <c>AllowHardware</c>, executors = the web executor plus the production
/// <see cref="HardwareExecutor"/> on its own Win32 UI thread. Starts only with <c>UIX_TEST_INPUT=1</c> (CLAUDE.md, hardware input).
/// </summary>
public sealed class ExtensionEdgeHardwareFixture : ExtensionActionFixture
{
    private Win32UiThread? _ui;
    private WindowsHardwarePlatform? _hardware;

    public override string Window => "window[process=\"msedge.exe\", name^=\"Uix Web Actions\"]";

    private protected override string? BrowserExe => EdgeSession.EdgeExe;

    private protected override bool Enabled => Environment.GetEnvironmentVariable("UIX_TEST_INPUT") == "1";

    private protected override EdgeLaunch Launch(string chromium, string extension) =>
        base.Launch(chromium, extension) with { Urls = [Server.Url("actions.html")], App = true, DevTools = false, Height = 820 };

    private protected override ActionPolicy CreatePolicy(string browser) => base.CreatePolicy(browser) with { AllowHardware = true };

    private protected override async Task PrepareAsync() => _ui = await Win32UiThread.StartAsync("Uix.Test.WebHardware");

    private protected override IActionExecutors CreateExecutors(ActionRuntime runtime)
    {
        var web = new WebActionExecutor(Web, runtime.Policy.AllowsOrigin);
        _hardware = new WindowsHardwarePlatform(_ui!);
        var hardware = new HardwareExecutor(
            _hardware, runtime.Platform, runtime.Drivers, tech => tech == WebDriver.TechName ? web : null, runtime.Policy, runtime.Log, runtime.PickerActive);
        return new WebHardwareExecutors(web, hardware);
    }

    private protected override void DisposeExtras()
    {
        _hardware?.Dispose();
        _ui?.Dispose();
    }

    private sealed class WebHardwareExecutors(WebActionExecutor web, HardwareExecutor hardware) : IActionExecutors
    {
        public IActionExecutor? Semantic(string tech) => tech == WebDriver.TechName ? web : null;

        public IActionExecutor? Hardware => hardware;
    }
}
