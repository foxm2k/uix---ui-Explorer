using System.Diagnostics;

namespace Uix.Protocol;

/// <summary>Version and endpoint conventions shared by the daemon and all clients.</summary>
public static class ProtocolInfo
{
    /// <summary>Protocol version; bumped only for breaking changes (see SPEC §6).</summary>
    public const int Version = 1;

    /// <summary>Pipe name of the daemon for the given Windows session (without the <c>\\.\pipe\</c> prefix).</summary>
    public static string GetPipeName(int sessionId) => $"uix.v{Version}.{sessionId}";

    /// <summary>Pipe name of the daemon for the current Windows session.</summary>
    public static string CurrentPipeName
    {
        get
        {
            using var self = Process.GetCurrentProcess();
            return GetPipeName(self.SessionId);
        }
    }

    /// <summary>Default location of the discovery file (<c>%LOCALAPPDATA%\Uix\daemon.json</c>).</summary>
    public static string DefaultDiscoveryFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "daemon.json");
}
