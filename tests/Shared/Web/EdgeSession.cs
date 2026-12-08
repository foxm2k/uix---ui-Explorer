using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Uix.Tests.Shared;

/// <param name="Urls">Pages to open: one app window (<paramref name="App"/>) or one tab per URL.</param>
/// <param name="Scale">Chromium's device scale factor (<c>--force-device-scale-factor</c>).</param>
/// <param name="ZoomPercent">Default browser zoom of the profile (written to its Preferences before the start).</param>
/// <param name="Exe">Another Chromium build (S28: Playwright-Chromium with the test extension); <c>null</c> = Edge.</param>
/// <param name="Extra">Additional command-line arguments (e.g. <c>--load-extension</c>).</param>
/// <param name="DevTools">
/// <c>false</c> = no <c>--remote-debugging-port</c> at all (S29a: the extension's actions are tested without any DevTools access);
/// the page then comes from <c>--app=</c> (Playwright-Chromium ignores a plain start URL) and <see cref="EdgeSession.Port"/> is 0.
/// </param>
public sealed record EdgeLaunch(
    IReadOnlyList<string> Urls, bool App = true, double Scale = 1.0, int ZoomPercent = 100, int X = 40, int Y = 40, int Width = 900, int Height = 780,
    string? Exe = null, IReadOnlyList<string>? Extra = null, bool DevTools = true);

/// <summary>
/// A private Microsoft Edge for desktop tests (S15): its own temporary <c>--user-data-dir</c> (never the user's browser, which
/// ignores the debugging port anyway), <c>--remote-debugging-port=0</c> (the port is read from <c>DevToolsActivePort</c>), scale
/// and zoom per test. <see cref="Dispose"/> kills the browser's process tree and deletes the profile.
/// Edge may hand the start over to a new browser process and let the launched one exit at once (exit code 0, seen with Edge 139 on
/// 2026-12-02): the browser is therefore the process that listens on the reported debugging port, never just the launched one.
/// </summary>
internal sealed class EdgeSession : IDisposable
{
    private readonly Process _launcher;
    private readonly Process _process;
    private bool _disposed;

    private EdgeSession(Process launcher, Process process, string profile, int port)
    {
        _launcher = launcher;
        _process = process;
        ProfileDirectory = profile;
        Port = port;
    }

    /// <summary>Path of <c>msedge.exe</c>, <c>null</c> if Edge is not installed.</summary>
    public static string? EdgeExe { get; } = new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
    }.FirstOrDefault(File.Exists);

    /// <summary>The browser process (owner of the windows and the debugging port).</summary>
    public int ProcessId => _process.Id;

    public int Port { get; }

    public string Endpoint => $"http://127.0.0.1:{Port}";

    public string ProfileDirectory { get; }

    public bool HasExited => _process.HasExited;

    /// <summary>Starts Edge and waits for its debugging port; skips the test if Edge is not installed.</summary>
    public static EdgeSession Launch(EdgeLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        var exe = launch.Exe ?? EdgeExe;
        if (exe is null)
        {
            Assert.Skip("Microsoft Edge is not installed.");
        }

        var profile = Path.Combine(Path.GetTempPath(), $"uix-edge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(profile, "Default"));
        if (launch.ZoomPercent != 100)
        {
            // Chromium stores zoom as a level: factor = 1.2^level; "x" is the key of the default storage partition.
            var level = Math.Log(launch.ZoomPercent / 100.0) / Math.Log(1.2);
            File.WriteAllText(Path.Combine(profile, "Default", "Preferences"),
                JsonSerializer.Serialize(new { partition = new { default_zoom_level = new { x = level } } }));
        }

        // ShellExecute: Edge must not inherit the test host's output handles. Edge hands over to a new browser process, and a
        // helper outside the killed tree (e.g. crashpad of the launcher) kept them open once, so `dotnet test` waited for hours.
        var info = new ProcessStartInfo(exe) { UseShellExecute = true };
        foreach (var argument in new[]
                 {
                     $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check",
                     // CalculateNativeWinOcclusion: a fully covered window (e.g. a maximized app of the user) would count as
                     // hidden, and Chromium exposes no page content via UIA for hidden pages (found in S16).
                     "--disable-sync", "--disable-features=msEdgeSidebarV2,EdgeCollections,msSmartScreenProtection,CalculateNativeWinOcclusion",
                     string.Create(CultureInfo.InvariantCulture, $"--force-device-scale-factor={launch.Scale}"),
                     string.Create(CultureInfo.InvariantCulture, $"--window-position={launch.X},{launch.Y}"),
                     string.Create(CultureInfo.InvariantCulture, $"--window-size={launch.Width},{launch.Height}"),
                 })
        {
            info.ArgumentList.Add(argument);
        }

        if (launch.DevTools)
        {
            info.ArgumentList.Add("--remote-debugging-port=0");
        }

        foreach (var argument in launch.Extra ?? [])
        {
            info.ArgumentList.Add(argument);
        }

        if (launch.App)
        {
            info.ArgumentList.Add("--app=" + launch.Urls[0]);
        }
        else
        {
            foreach (var url in launch.Urls)
            {
                info.ArgumentList.Add(url);
            }
        }

        var launcher = Process.Start(info) ?? throw new InvalidOperationException("Edge did not start.");
        if (!launch.DevTools)
        {
            return WithoutDevTools(launcher, exe, profile);
        }

        var portFile = Path.Combine(profile, "DevToolsActivePort");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (TryReadPort(portFile) is { } port && BrowserListeningOn(port) is { } browser)
            {
                return new EdgeSession(launcher, browser, profile, port);
            }

            if (launcher.HasExited && launcher.ExitCode != 0)
            {
                break; // a real failure (a hand-over exits with 0 and the new browser writes the port file)
            }

            Thread.Sleep(50);
        }

        KillTree(launcher);
        if (TryReadPort(portFile) is { } late && BrowserListeningOn(late) is { } orphan)
        {
            KillTree(orphan);
        }

        TryDelete(profile);
        throw new InvalidOperationException("Edge did not report a DevTools port.");
    }

    /// <summary>
    /// Without a debugging port the browser is the process of this image with the profile on its command line and no
    /// <c>--type=</c> (renderers, GPU and utility processes have one), once it shows a window.
    /// </summary>
    private static EdgeSession WithoutDevTools(Process launcher, string exe, string profile)
    {
        var sw = Stopwatch.StartNew();
        Process? browser = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(30))
        {
            browser ??= ProcessTable.Query(Path.GetFileName(exe))
                .Where(p => p.CommandLine.Contains(profile, StringComparison.OrdinalIgnoreCase) && !p.CommandLine.Contains("--type=", StringComparison.Ordinal))
                .Select(p => TryGetProcess(p.ProcessId))
                .FirstOrDefault(p => p is not null);
            if (browser is not null)
            {
                browser.Refresh();
                if (!browser.HasExited && browser.MainWindowHandle != 0)
                {
                    return new EdgeSession(launcher, browser, profile, 0);
                }
            }

            Thread.Sleep(200);
        }

        if (browser is not null)
        {
            KillTree(browser);
        }

        KillTree(launcher);
        TryDelete(profile);
        throw new InvalidOperationException("The browser did not show a window.");
    }

    private static Process? TryGetProcess(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The process listening on the loopback debugging port (the browser process), or <c>null</c> while there is none.</summary>
    private static Process? BrowserListeningOn(int port)
    {
        foreach (var socket in Uix.Platform.Windows.TcpListeners.All())
        {
            if (socket.Port == port && socket.IsLoopback)
            {
                try
                {
                    return Process.GetProcessById(socket.ProcessId);
                }
                catch (ArgumentException)
                {
                    return null; // just exited
                }
            }
        }

        return null;
    }

    /// <summary>Kills the browser (AK-C3: "browser closed").</summary>
    public void Kill()
    {
        KillTree(_process);
        KillTree(_launcher);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        KillTree(_process);
        KillTree(_launcher);
        _process.Dispose();
        _launcher.Dispose();
        TryDelete(ProfileDirectory);
    }

    private static int? TryReadPort(string file)
    {
        try
        {
            var first = File.ReadAllText(file).Split('\n')[0].Trim();
            return int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port > 0 ? port : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.WaitForExit(10_000);
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    private static void TryDelete(string directory)
    {
        for (var attempt = 0; attempt < 20 && Directory.Exists(directory); attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(250); // child processes release their files with a delay
            }
        }
    }
}
