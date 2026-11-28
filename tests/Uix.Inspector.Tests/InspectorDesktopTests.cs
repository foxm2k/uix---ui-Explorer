using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Daemon.Tests.Fakes;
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

            // The page's UIA elements belong to the WebView2 browser process (a direct child of the Inspector), which the
            // shell reports in hostProcessIds: a pick there is treated as "clicked into the Inspector" (cancel).
            var bounds = window.BoundingRectangle;
            var center = new System.Drawing.Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
            var hit = RunUixWithOutput("at", center.X.ToString(CultureInfo.InvariantCulture), center.Y.ToString(CultureInfo.InvariantCulture), "--json");
            Assert.Equal(0, hit.Exit);
            var pid = JsonDocument.Parse(hit.Out).RootElement.GetProperty("node").GetProperty("pid").GetInt32();
            using var owner = Process.GetProcessById(pid);
            var parent = ParentProcessId(pid);
            Assert.True(
                pid == process.Id || (owner.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) && parent == process.Id),
                $"element inside the Inspector belongs to {owner.ProcessName} ({pid}, parent {parent}), not to the shell or its WebView2 browser process");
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

    /// <summary>
    /// S6 end to end: tree, Pick button, hover status, picked → path revealed, properties, selector preview, Highlight,
    /// cancel. The daemon's picker runs on a fake platform (no global hooks); only the Inspector window is operated, via UIA.
    /// </summary>
    [Fact]
    public async Task Pick_flow_reveals_the_element_with_properties_and_selector()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root from tree.roots", substring: true);
            Assert.Equal(0, daemon.Elements.Calls.Count(c => c.Method == "children")); // lazy: nothing expanded yet

            // Pick: the page calls picker.start; the fake platform then plays the mouse.
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start from the Pick button");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status from picker.hover");
            daemon.Platform.Input.Click(5, 150);

            // picked: path expanded, element selected, properties loaded, selector shown.
            await WaitForTextAsync(window, "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\"]", "selector preview", substring: true);
            await WaitForTextAsync(window, "unique", "uniqueness badge");
            await WaitForTextAsync(window, "Fake App", "window row of the revealed path", substring: true);
            await WaitForTextAsync(window, "AutomationId", "property panel");
            await WaitForTextAsync(window, "Invoke", "patterns");
            Assert.Contains(daemon.Elements.Calls, c => c.Method == "properties" && c.ElementId == "e:101");
            Assert.Contains(daemon.Elements.Calls, c => c.Method == "children" && c.ElementId == FakeElementService.WindowId);
            Assert.False(daemon.Server.Picker.IsActive);

            // Highlight the selected (picked) element.
            Invoke(await WaitForButtonAsync(window, "Highlight"));
            await WaitForTextAsync(window, "Highlighted button · Element 1.", "highlight confirmation");

            // A second pick, cancelled from the page.
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "second picker.start");
            Invoke(await WaitForButtonAsync(window, "Cancel pick"));
            await WaitForTextAsync(window, "Pick cancelled.", "cancel message");
            await Wait.UntilAsync(() => !daemon.Server.Picker.IsActive && daemon.Platform.Input!.Stopped, because: "the picker must end");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>Parent process id via CIM (no P/Invoke in tests): the WebView2 browser process is a direct child of the shell.</summary>
    private static int ParentProcessId(int pid)
    {
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", $"(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').ParentProcessId"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        var output = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit(TimeSpan.FromSeconds(30));
        return int.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) ? parent : -1;
    }

    private static void Invoke(AutomationElement button) => button.Patterns.Invoke.Pattern.Invoke();

    private static Task<AutomationElement> WaitForButtonAsync(Window window, string name) =>
        WaitForAsync(
            () => window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button).And(cf.ByName(name))),
            TimeSpan.FromSeconds(20),
            $"button '{name}'");

    private static void StopRealDaemon()
    {
        RunUix("stop");
        var deadline = Stopwatch.StartNew();
        while (RunUix("status") == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(100);
        }
    }

    private static int RunUix(params string[] args) => RunUixWithOutput(args).Exit;

    private static (int Exit, string Out) RunUixWithOutput(params string[] args)
    {
        using var uix = Process.Start(new ProcessStartInfo(RepoPaths.UixExe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var stdout = uix.StandardOutput.ReadToEndAsync();
        _ = uix.StandardError.ReadToEndAsync();
        if (!uix.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            uix.Kill();
            Assert.Fail($"uix {string.Join(' ', args)} did not exit");
        }

        return (uix.ExitCode, stdout.Result);
    }

    private static Window? FindWindow(UIA3Automation automation, int processId) =>
        automation.GetDesktop()
            .FindAllChildren(cf => cf.ByProcessId(processId))
            .Select(e => e.AsWindow())
            .FirstOrDefault(w => w.Title.StartsWith("Uix Inspector", StringComparison.Ordinal));

    private static Task WaitForTextAsync(Window window, string text, string what, TimeSpan? timeout = null, bool substring = false) =>
        WaitForAsync(
            () => window.FindFirstDescendant(cf => substring
                ? cf.ByName(text, FlaUI.Core.Definitions.PropertyConditionFlags.MatchSubstring)
                : cf.ByName(text)),
            timeout ?? TimeSpan.FromSeconds(20),
            $"{what} ('{text}')");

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
