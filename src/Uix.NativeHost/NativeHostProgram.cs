using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using Uix.Platform.Windows;
using Uix.Protocol;
using Uix.Protocol.Bridge;

namespace Uix.NativeHost;

/// <summary>
/// Entry point of <c>Uix.NativeHost.exe</c> and of the debug alias <c>uix native-host</c> (SPEC-PHASE6 §4.1). The browser calls
/// <c>&lt;path&gt; chrome-extension://&lt;id&gt;/ [--parent-window=&lt;hwnd&gt;]</c>; an origin that is neither the pinned
/// production extension nor listed in a host manifest next to the executable ends the host at once (exit 2).
/// </summary>
public static class NativeHostProgram
{
    public const int ExitBadOrigin = 2;

    /// <summary>Image names of Chromium browsers a native host may run under.</summary>
    public static IReadOnlySet<string> BrowserImages => BridgeInfo.BrowserImages;

    /// <summary>Images a daemon may run as (the CLI hosts it: <c>uix daemon</c>).</summary>
    public static IReadOnlySet<string> DaemonImages { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "uix.exe" };

    public static string Version => typeof(NativeHostProgram).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static async Task<int> Main(string[] args) => await RunAsync(args, CancellationToken.None).ConfigureAwait(false);

    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        var log = new FileHostLog(FileHostLog.DefaultPath);
        var origin = args.FirstOrDefault(a => a.StartsWith("chrome-extension://", StringComparison.Ordinal)) ?? "";
        var allowed = AllowedOrigins(AppContext.BaseDirectory);
        if (!allowed.Contains(origin))
        {
            // The origin itself is not content: it is the caller's id and helps a user who installed a custom build.
            log.Write($"refused caller '{(origin.Length <= 80 ? origin : origin[..80])}' (not an allowed extension origin); exiting");
            return ExitBadOrigin;
        }

        var parentWindow = args.Select(a => a.StartsWith("--parent-window=", StringComparison.Ordinal) && long.TryParse(a["--parent-window=".Length..], out var h) ? h : 0)
            .FirstOrDefault(h => h != 0);
        var (browserPid, browserExe) = FindBrowser();
        var hello = new HostHello { HostVersion = Version, Origin = origin, BrowserPid = browserPid, BrowserExe = browserExe, ParentWindow = parentWindow };
        log.Write($"started for {origin} (browser {browserExe ?? "?"} {browserPid}, host {Version})");
        var relay = new NativeHostRelay(hello, ConnectAsync(log), log);
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        var exit = await relay.RunAsync(stdin, stdout, cancellationToken).ConfigureAwait(false);
        log.Write($"exit {exit}");
        return exit;
    }

    /// <summary>
    /// The pinned production origin plus the <c>allowed_origins</c> of every host manifest (<c>type: "stdio"</c>) in
    /// <paramref name="directory"/> – <c>uix ext install</c> writes <c>uix.bridge.json</c> there, tests write their own.
    /// </summary>
    public static IReadOnlySet<string> AllowedOrigins(string directory)
    {
        var origins = new HashSet<string>(StringComparer.Ordinal) { BridgeInfo.OriginOf(BridgeInfo.ProductionExtensionId) };
        if (!Directory.Exists(directory))
        {
            return origins;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "stdio" &&
                    root.TryGetProperty("allowed_origins", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in list.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.String && IsExtensionOrigin(entry.GetString()!))
                        {
                            origins.Add(entry.GetString()!);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // not a host manifest (runtimeconfig.json, deps.json, …)
            }
        }

        return origins;
    }

    /// <summary><c>chrome-extension://</c> + 32 letters a–p + <c>/</c>.</summary>
    public static bool IsExtensionOrigin(string origin) =>
        origin.Length == "chrome-extension://".Length + 33 && origin.StartsWith("chrome-extension://", StringComparison.Ordinal) && origin[^1] == '/' &&
        origin["chrome-extension://".Length..^1].All(c => c is >= 'a' and <= 'p');

    /// <summary>
    /// The browser above the host: the first Chromium browser in the parent chain (the browser starts hosts through <c>cmd.exe</c>,
    /// P-W2). Tests that start the host themselves name their test browser in <c>UIX_NATIVE_HOST_BROWSER_PID</c>, which only counts
    /// when no browser is in the chain.
    /// </summary>
    private static (int Pid, string? Image) FindBrowser()
    {
        foreach (var (pid, image) in ProcessInfo.AncestorChain(Environment.ProcessId).Skip(1))
        {
            if (BrowserImages.Contains(image))
            {
                return (pid, image);
            }
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("UIX_NATIVE_HOST_BROWSER_PID"), out var testPid) && ProcessInfo.Describe(testPid) is { ImageName: { } name } &&
            BrowserImages.Contains(name))
        {
            return (testPid, name);
        }

        return (0, null);
    }

    /// <summary>
    /// Discovery (SPEC-PHASE6 §3): <c>UIX_PIPE</c> from the inherited environment, else the session's <c>daemon.json</c>; the bridge
    /// pipe is that name plus <c>.web</c>. The server must be a Uix daemon of the same user (pipe ACL) running as <c>uix.exe</c>;
    /// tests that host the bridge in their own process name its image path in <c>UIX_NATIVE_HOST_TRUSTED_SERVER</c>.
    /// </summary>
    private static DaemonConnector ConnectAsync(IHostLog log)
    {
        string? lastRefused = null;
        return async cancellationToken =>
        {
            var clientPipe = Environment.GetEnvironmentVariable("UIX_PIPE") is { Length: > 0 } fromEnv ? fromEnv : DiscoveredPipe();
            if (clientPipe is null)
            {
                return null;
            }

            var pipe = new NamedPipeClientStream(".", BridgeInfo.PipeName(clientPipe), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
                await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            var server = ProcessInfo.PipeServerProcessId(pipe.SafePipeHandle) is { } pid ? ProcessInfo.Describe(pid) : null;
            if (!IsTrustedServer(server))
            {
                var what = server?.ImageName ?? "unknown process";
                if (what != lastRefused)
                {
                    log.Write($"refused the bridge pipe server ({what}): not a Uix daemon");
                    lastRefused = what;
                }

                await pipe.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return pipe;
        };
    }

    private static bool IsTrustedServer(ProcessDetails? server) =>
        server is { ImageName: { } image, ImagePath: { } path } &&
        (DaemonImages.Contains(image) ||
         (Environment.GetEnvironmentVariable("UIX_NATIVE_HOST_TRUSTED_SERVER") is { Length: > 0 } trusted && string.Equals(Path.GetFullPath(trusted), path, StringComparison.OrdinalIgnoreCase)));

    private static string? DiscoveredPipe()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(ProtocolInfo.DefaultDiscoveryFilePath));
            return document.RootElement.TryGetProperty("pipe", out var pipe) && pipe.ValueKind == JsonValueKind.String ? pipe.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
