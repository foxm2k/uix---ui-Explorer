using Uix.Protocol;

namespace Uix.Client;

public sealed record UixClientOptions
{
    /// <summary>Name reported in <c>system.hello</c>.</summary>
    public string ClientName { get; init; } = "uix-client";

    /// <summary>Pipe name without the <c>\\.\pipe\</c> prefix.</summary>
    public string PipeName { get; init; } = ProtocolInfo.CurrentPipeName;

    /// <summary>Start the daemon if none is running.</summary>
    public bool AutoStart { get; init; } = true;

    /// <summary>Daemon executable; defaults to <c>uix.exe</c> next to the running application.</summary>
    public string? DaemonExecutablePath { get; init; }

    public string DaemonArguments { get; init; } = "daemon --background";

    /// <summary>How long a single connection attempt waits for the pipe.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How long to wait for an auto-started daemon to accept connections.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Optional progress messages (e.g. "starting daemon…").</summary>
    public Action<string>? Status { get; init; }

    /// <summary>Environment variable with the daemon's pipe name (like the Python client and exported code, S27).</summary>
    public const string PipeVariable = "UIX_PIPE";

    /// <summary>
    /// The defaults with the pipe from <c>UIX_PIPE</c> if it is set. An explicit pipe never auto-starts a daemon (a started daemon
    /// listens on the session pipe), as in the Python client.
    /// </summary>
    public static UixClientOptions FromEnvironment()
    {
        var pipe = Environment.GetEnvironmentVariable(PipeVariable);
        return string.IsNullOrWhiteSpace(pipe) ? new UixClientOptions() : new UixClientOptions { PipeName = pipe.Trim(), AutoStart = false };
    }
}

public sealed class DaemonNotRunningException(string message) : Exception(message);
