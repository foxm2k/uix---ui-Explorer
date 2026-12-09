using System.Reflection;
using System.Text.Json;
using Uix.Daemon.Actions;
using Uix.Daemon.Windows;
using Uix.Driver.Cdp;
using Uix.Driver.Cdp.Actions;
using Uix.Driver.Java;
using Uix.Driver.Java.Actions;
using Uix.Driver.Msaa;
using Uix.Driver.Msaa.Actions;
using Uix.Driver.Ocr;
using Uix.Driver.Ocr.Actions;
using Uix.Driver.Sap;
using Uix.Driver.Sap.Actions;
using Uix.Driver.Uia;
using Uix.Driver.Web;
using Uix.Driver.Web.Actions;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Protocol;
using Uix.Protocol.Bridge;
using Uix.Protocol.Dtos;

namespace Uix.Daemon;

/// <param name="PipeName">Defaults to the per-session pipe (<see cref="ProtocolInfo.CurrentPipeName"/>).</param>
/// <param name="DiscoveryFilePath">Defaults to <see cref="ProtocolInfo.DefaultDiscoveryFilePath"/>; empty string disables it.</param>
/// <param name="Automation">UI Automation backend (<c>--automation uia3|uia2</c>).</param>
/// <param name="CdpOptions">CDP driver settings (S15); <c>null</c> = <c>%LOCALAPPDATA%\Uix\config.json</c> plus <c>UIX_CDP_ENDPOINTS</c>.</param>
/// <param name="MsaaOptions">MSAA/IA2 driver settings (S16); <c>null</c> = <c>drivers.msaa</c> of <c>%LOCALAPPDATA%\Uix\config.json</c>.</param>
/// <param name="JavaOptions">Java Access Bridge settings (S17); <c>null</c> = <c>drivers.java</c> of <c>%LOCALAPPDATA%\Uix\config.json</c>.</param>
/// <param name="OcrOptions">OCR driver settings (S25); <c>null</c> = <c>drivers.ocr</c> of <c>%LOCALAPPDATA%\Uix\config.json</c>.</param>
/// <param name="WebOptions">
/// Settings of the browser-extension driver (S28); <c>null</c> = <c>drivers.web</c> of <c>%LOCALAPPDATA%\Uix\config.json</c>. Its
/// bridge pipe is <c>&lt;pipe&gt;.web</c>.
/// </param>
/// <param name="SapOptions">
/// SAP GUI Scripting driver settings (S30); <c>null</c> = <c>drivers.sap</c> of <c>%LOCALAPPDATA%\Uix\config.json</c> plus the test profile
/// of <c>UIX_SAP_TEST_ROT</c>.
/// </param>
/// <param name="Actions">Action policy (SPEC-PHASE4 §3.2); <c>null</c> = read-only.</param>
/// <param name="ShutdownRunning">
/// <c>--replace</c>: asks a daemon already running on this pipe to shut down (<c>system.shutdown</c>); the host then waits up to 5 s
/// for its single-instance object. <c>null</c> = a second daemon ends with <see cref="DaemonHost.ExitAlreadyRunning"/>.
/// </param>
public sealed record DaemonHostOptions(
    IDaemonLog Log, string? PipeName = null, string? DiscoveryFilePath = null, UiaAutomationKind Automation = UiaAutomationKind.Uia3,
    CdpOptions? CdpOptions = null,
    MsaaOptions? MsaaOptions = null,
    JavaOptions? JavaOptions = null,
    ActionPolicy? Actions = null,
    OcrOptions? OcrOptions = null,
    Func<CancellationToken, Task>? ShutdownRunning = null,
    WebOptions? WebOptions = null,
    SapOptions? SapOptions = null);

/// <summary>Composes the real Windows daemon (UIA driver, hooks, overlay) and runs it until cancelled or shut down.</summary>
public static class DaemonHost
{
    public const int ExitOk = 0;
    public const int ExitAlreadyRunning = 3;

    /// <summary>Named kernel object that marks "a daemon runs in this session" (no thread affinity, unlike a mutex).</summary>
    public const string SingleInstanceName = @"Local\Uix.Daemon.v1";

    /// <summary>How long <c>--replace</c> waits for the running daemon to release its single-instance object.</summary>
    public static readonly TimeSpan ReplaceTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Single-instance object of a pipe: the session pipe uses <see cref="SingleInstanceName"/>, a private pipe (<c>--pipe</c>, tests)
    /// its own, so a private daemon never collides with the session's.
    /// </summary>
    public static string SingleInstanceNameFor(string? pipeName) =>
        pipeName is null || pipeName == ProtocolInfo.CurrentPipeName ? SingleInstanceName : $"{SingleInstanceName}.{pipeName}";

    /// <summary>
    /// Feature flags reported by <c>system.hello</c> (S8: <c>pause</c> = F2 pause with <c>picker.paused</c>; S10: <c>screenshot</c> =
    /// <c>element.screenshot</c>; S11 <c>fuzzy</c>; S12a <c>spatial</c>; S14 <c>multitech</c> = <c>tech::</c> switches, namespaces, <c>[key]</c>,
    /// stitching and <c>driverStatus</c>; S19 <c>actions</c>; S24 <c>treeWatch</c> = <c>tree.watch</c>/<c>tree.unwatch</c>/<c>tree.changed</c>;
    /// S26 <c>snapshot</c>; S27 <c>recorder</c> = <c>recorder.*</c> and <c>code.export</c>).
    /// </summary>
    public static IReadOnlyList<string> Capabilities { get; } =
        ["picker", "tree", "properties", "selectors", "highlight", "generator", "pause", "screenshot", "fuzzy", "spatial", "multitech", "actions", "treeWatch", "snapshot", "recorder"];

    /// <summary>Capabilities of a daemon with the given backend: UIA2 adds <c>uia2</c>.</summary>
    public static IReadOnlyList<string> CapabilitiesFor(UiaAutomationKind automation) =>
        automation == UiaAutomationKind.Uia2 ? [.. Capabilities, "uia2"] : Capabilities;

    public static string ServerVersion { get; } =
        typeof(DaemonHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public static async Task<int> RunAsync(DaemonHostOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var log = options.Log;

        var instanceName = SingleInstanceNameFor(options.PipeName);
        var instance = new EventWaitHandle(false, EventResetMode.ManualReset, instanceName, out var createdNew);
        if (!createdNew && options.ShutdownRunning is { } shutdown)
        {
            log.Info("--replace: asking the running daemon to shut down");
            instance.Dispose();
            try
            {
                await shutdown(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Warn($"--replace: shutdown request failed: {ex.Message}");
            }

            var deadline = DateTime.UtcNow + ReplaceTimeout;
            do
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                instance = new EventWaitHandle(false, EventResetMode.ManualReset, instanceName, out createdNew);
                if (!createdNew)
                {
                    instance.Dispose();
                }
            }
            while (!createdNew && DateTime.UtcNow < deadline);
        }

        using var instanceScope = instance;
        if (!createdNew)
        {
            log.Warn("another Uix daemon is already running in this session");
            return ExitAlreadyRunning;
        }

        if (!DpiAwareness.EnsurePerMonitorV2())
        {
            log.Warn("process is not per-monitor DPI aware; coordinates may be wrong on scaled displays");
        }

        var pipeName = options.PipeName ?? ProtocolInfo.CurrentPipeName;
        // A private pipe writes no discovery file: clients of the session must never find a test or script daemon.
        var discoveryPath = options.DiscoveryFilePath ?? (options.PipeName is null ? ProtocolInfo.DefaultDiscoveryFilePath : "");

        // Pool overlays are created on demand: report a refused capture exclusion whenever it happens.
        Action<string> exclusionRefused = title =>
            log.Warn($"overlay window '{title}' could not be excluded from screen capture; highlights may appear in screenshots");
        HighlightOverlay.CaptureExclusionRefused += exclusionRefused;
        using var unsubscribe = new CallbackOnDispose(() => HighlightOverlay.CaptureExclusionRefused -= exclusionRefused);
        using var ui = await Win32UiThread.StartAsync().ConfigureAwait(false);
        ui.UnhandledException += ex => log.Error($"UI thread: {ex}");
        await using var overlay = await HighlightOverlay.CreateAsync(ui).ConfigureAwait(false);
        await using var highlightPool = await HighlightOverlayPool.CreateAsync(ui).ConfigureAwait(false);
        using var driver = new UiaDriver(UiaDriverOptions.Default with { Automation = options.Automation });
        driver.WorkerAbandoned += name => log.Warn($"UIA worker {name} abandoned after a hung call");
        driver.LaneClosed += lane => log.Info($"UIA worker lane {lane} closed (idle)");
        log.Info($"UI Automation backend: {(options.Automation == UiaAutomationKind.Uia2 ? "UIA2 (managed)" : "UIA3 (COM)")}, one worker lane per target process");

        // S15: the CDP driver connects to browsers only on first use; a missing endpoint never stops the daemon (invariant 14).
        var cdpOptions = options.CdpOptions ?? CdpOptions.Load();
        foreach (var warning in cdpOptions.Warnings)
        {
            log.Warn($"cdp: {warning}");
        }

        await using var cdp = new CdpDriver(cdpOptions);

        // S16: MSAA/IA2 starts its STA lanes only on first use; it is used explicitly (msaa::, --tech msaa), never stitched.
        var msaaOptions = options.MsaaOptions ?? MsaaOptions.Load();
        foreach (var warning in msaaOptions.Warnings)
        {
            log.Warn($"msaa: {warning}");
        }

        using var msaa = new MsaaDriver(msaaOptions);

        // S17: the Java Access Bridge is loaded and started only for the first Java window or java:: selector; a missing DLL, a JVM
        // without the bridge or a 32-bit JVM are diagnoses in driverStatus, never a reason to fail (invariant 14).
        var javaOptions = options.JavaOptions ?? JavaOptions.Load();
        foreach (var warning in javaOptions.Warnings)
        {
            log.Warn($"java: {warning}");
        }

        using var java = new JavaDriver(javaOptions);
        java.Log += message => log.Info($"java: {message}");

        // S25: local OCR, strictly opt-in (invariant 22): the worker and the engine start with the first ocr:: segment or tech "ocr";
        // only the language probe runs at start (a short-lived thread of its own, no capture), so driverStatus can name a missing
        // OCR language (invariant 14).
        var ocrOptions = options.OcrOptions ?? OcrOptions.Load();
        foreach (var warning in ocrOptions.Warnings)
        {
            log.Warn($"ocr: {warning}");
        }

        using var ocr = new OcrDriver(ocrOptions, WindowsOcrScreen.Instance, OcrEngines.Windows, new UiaOcrHosts(driver));

        // S28: the browser extension connects through its native host to the bridge pipe <pipe>.web; without a browser the driver is
        // unavailable (invariant 14). S29a: daemon.hello offers actions (and the session sends act.*) only if the policy enables
        // actions, allows the web driver and names allowedOrigins (SPEC-PHASE6 §8.3, invariant 24).
        var policy = options.Actions ?? ActionPolicy.Disabled;
        var webOptions = (options.WebOptions ?? WebOptions.Load()) with { ActionsEnabled = WebActionsEnabled(policy) };
        foreach (var warning in webOptions.Warnings)
        {
            log.Warn($"web: {warning}");
        }

        await using var web = new WebDriver(webOptions, log: message => log.Info(message));

        // S30: SAP GUI Scripting, used only explicitly (sap::); claims and status without COM (invariant 26). No lane until first use.
        var sapOptions = options.SapOptions ?? SapOptions.Load();
        foreach (var warning in sapOptions.Warnings)
        {
            log.Warn($"sap: {warning}");
        }

        using var sap = new SapDriver(sapOptions);
        var registry = new ElementRegistry();

        // S20: executors exist only with --allow-actions (the factory is called only then, invariant 8); the flash overlay is lazy.
        await using var flash = new WindowsActionFlash(ui, log);
        await using var recorder = new WindowsRecorderPlatform(ui);
        var serverOptions = new DaemonServerOptions(pipeName, ServerVersion, CapabilitiesFor(options.Automation));
        await using var server = new DaemonServer(
            serverOptions, new WindowsPickerPlatform(ui, overlay),
            new UiaElementService(driver, registry, foreign: [new CdpInspectionDriver(cdp), new MsaaInspectionDriver(msaa), new JavaInspectionDriver(java), new OcrInspectionDriver(ocr), new WebInspectionDriver(web), new SapInspectionDriver(sap)], log: log), log,
            new WindowsHighlightPlatform(highlightPool), new WindowsScreenCapturePlatform(),
            new ActionComposition(
                policy, new WindowsActionPlatform(),
                [
                    new UiaActionableDriver(driver), new CdpActionableDriver(cdp), new MsaaActionableDriver(msaa), new JavaActionableDriver(java),
                    new OcrActionableDriver(ocr), new WebActionableDriver(web), new SapActionableDriver(sap),
                ],
                ExecutorFactory: runtime => new WindowsActionExecutors(driver, cdp, msaa, java, web, sap, ui, runtime),
                Flash: flash),
            recorder);

        var run = server.RunAsync(cancellationToken);
        await server.Listening.ConfigureAwait(false);
        log.Info($"Uix daemon {ServerVersion} listening on \\\\.\\pipe\\{pipeName} (pid {Environment.ProcessId})");
        web.StartBridge(BridgeInfo.PipeName(pipeName));
        log.Info(webOptions.Enabled ? $"web driver: bridge pipe \\\\.\\pipe\\{BridgeInfo.PipeName(pipeName)}" : "web driver: disabled");

        // First endpoint scan in the background (cheap Win32 + loopback probes), so the first system.hello does not wait for it.
        _ = Task.Run(() => log.Info($"cdp driver: {(cdp.Availability.IsReady ? "ready – " : "")}{cdp.StatusDetail}"), CancellationToken.None);
        _ = Task.Run(() => log.Info($"msaa driver: {msaa.StatusDetail}"), CancellationToken.None);
        _ = Task.Run(() => log.Info($"java driver: {java.StatusDetail}"), CancellationToken.None);
        _ = Task.Run(() => log.Info($"sap driver: {sap.StatusDetail}"), CancellationToken.None);
        _ = Task.Run(
            async () =>
            {
                if (ocr.Options.Enabled)
                {
                    await ocr.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
                }

                log.Info($"ocr driver: {ocr.StatusDetail}");
            },
            CancellationToken.None);
        if (discoveryPath.Length > 0)
        {
            WriteDiscoveryFile(discoveryPath, pipeName, log);
        }

        try
        {
            await run.ConfigureAwait(false);
        }
        finally
        {
            if (discoveryPath.Length > 0)
            {
                DeleteDiscoveryFile(discoveryPath, log);
            }

            log.Info("Uix daemon stopped");
        }

        return ExitOk;
    }

    /// <summary>Whether the web driver may offer and send actions (SPEC-PHASE6 §8.3): enabled policy, tech <c>web</c>, non-empty <c>allowedOrigins</c>.</summary>
    internal static bool WebActionsEnabled(ActionPolicy policy) =>
        policy.Enabled && policy.AllowsTech(WebDriver.TechName) && policy.AllowedOrigins.Count > 0;

    internal static void WriteDiscoveryFile(string path, string pipeName, IDaemonLog log)
    {
        try
        {
            var info = new DiscoveryInfo
            {
                Pipe = pipeName,
                Pid = Environment.ProcessId,
                ProtocolVersion = ProtocolInfo.Version,
                ServerVersion = ServerVersion,
                StartedAt = DateTimeOffset.Now,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(info, UixJson.Options));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            log.Warn($"could not write discovery file '{path}': {ex.Message}");
        }
    }

    internal static void DeleteDiscoveryFile(string path, IDaemonLog log)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var info = JsonSerializer.Deserialize<DiscoveryInfo>(File.ReadAllText(path), UixJson.Options);
            if (info?.Pid == Environment.ProcessId)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            log.Warn($"could not remove discovery file '{path}': {ex.Message}");
        }
    }
}

/// <summary>Runs an action on <see cref="Dispose"/> (scoped event subscriptions).</summary>
internal sealed class CallbackOnDispose(Action callback) : IDisposable
{
    public void Dispose() => callback();
}
