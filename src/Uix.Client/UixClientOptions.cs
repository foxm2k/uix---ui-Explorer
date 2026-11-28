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
}

public sealed class DaemonNotRunningException(string message) : Exception(message);
