using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// S5 end to end: the real <c>Uix.Inspector.exe</c> (WPF + WebView2 + built frontend) connects through the postMessage
/// bridge to a daemon RPC host, shows <c>system.hello</c>, reports a lost daemon and reconnects on its own. The page
/// content is read through UI Automation (WebView2 exposes the DOM as UIA elements).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class InspectorDesktopTests
{
    private static string InspectorExe => Path.Combine(RepoPaths.Root, "artifacts", "bin", "Uix.Inspector", RepoPaths.Pivot, "Uix.Inspector.exe");

    /// <summary>Default pipe, no daemon running: the Inspector starts the real <c>uix.exe</c> from the build output.</summary>
    [Fact]
    public async Task Inspector_auto_starts_the_real_daemon()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        StopRealDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "daemon started by the Inspector", "auto-start note", TimeSpan.FromSeconds(30));
            await WaitForTextAsync(window, "Connected", "status");
            await WaitForTextAsync(window, "uia", "driver from the real daemon");
            await WaitForTextAsync(window, "generator", "capability from the real daemon");
            Assert.Equal(0, RunUix("status"));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            StopRealDaemon();
        }
    }

    [Fact]
    public async Task Inspector_connects_shows_hello_and_reconnects_after_a_daemon_restart()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        var daemon = new TestDaemon();
        var pipe = daemon.PipeName;
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", pipe, "--no-autostart"]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            Assert.Equal("Uix Inspector", window.Title);

            await WaitForTextAsync(window, "9.9.9-test", "server version from system.hello");
            await WaitForTextAsync(window, "Connected", "status");
            await WaitForTextAsync(window, "WebView2 bridge", "bridge kind");
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 1, because: "the page holds one pipe");

            // Daemon goes away: the page shows it and retries without starting a daemon (--no-autostart anyway).
            await daemon.DisposeAsync();
            await WaitForTextAsync(window, "Disconnected", "status after the daemon stopped");

            // Daemon is back on the same pipe: the automatic retry reconnects.
            daemon = new TestDaemon(pipe);
            await WaitForTextAsync(window, "Connected", "status after the daemon came back", TimeSpan.FromSeconds(20));
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 1, because: "reconnected through a new pipe");

            // Closing the window closes the pipe.
            process.CloseMainWindow();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10));
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 0, because: "the Inspector's pipe must close with the window");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await daemon.DisposeAsync();
        }
    }

    private static void StopRealDaemon()
    {
        RunUix("stop");
        var deadline = Stopwatch.StartNew();
        while (RunUix("status") == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(100);
        }
    }

    private static int RunUix(string command)
    {
        using var uix = Process.Start(new ProcessStartInfo(RepoPaths.UixExe, [command])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        _ = uix.StandardOutput.ReadToEndAsync();
        _ = uix.StandardError.ReadToEndAsync();
        if (!uix.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            uix.Kill();
            Assert.Fail($"uix {command} did not exit");
        }

        return uix.ExitCode;
    }

    private static Window? FindWindow(UIA3Automation automation, int processId) =>
        automation.GetDesktop()
            .FindAllChildren(cf => cf.ByProcessId(processId))
            .Select(e => e.AsWindow())
            .FirstOrDefault(w => w.Title.StartsWith("Uix Inspector", StringComparison.Ordinal));

    private static Task WaitForTextAsync(Window window, string text, string what, TimeSpan? timeout = null) =>
        WaitForAsync(() => window.FindFirstDescendant(cf => cf.ByName(text)), timeout ?? TimeSpan.FromSeconds(20), $"{what} ('{text}')");

    private static async Task<T> WaitForAsync<T>(Func<T?> probe, TimeSpan timeout, string what)
        where T : class
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (probe() is { } found)
                {
                    return found;
                }
            }
            catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException)
            {
                // The WebView's accessibility tree is rebuilt while the page renders; try again.
            }

            if (sw.Elapsed > timeout)
            {
                Assert.Fail($"{what} did not appear within {timeout.TotalSeconds:0}s.");
            }

            await Task.Delay(200);
        }
    }
}
