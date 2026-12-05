using System.Diagnostics;
using System.Text;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>S8: <c>uix daemon --automation uia2</c> runs the daemon over UIA2 (FlaUI.UIA2); the CLI works the same.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliAutomationDesktopTests : IDisposable
{
    private readonly TestAppSession _app;

    public CliAutomationDesktopTests()
    {
        StopDaemon();
        _app = TestAppSession.Launch(TestAppKind.Wpf);
    }

    [Fact]
    public async Task Daemon_with_uia2_reports_it_and_serves_selectors()
    {
        using var daemon = StartForegroundDaemon("--automation", "uia2");
        var log = new StringBuilder();
        daemon.ErrorDataReceived += (_, e) =>
        {
            lock (log)
            {
                log.AppendLine(e.Data);
            }
        };
        daemon.BeginErrorReadLine();
        await WaitForDaemonAsync();

        var status = Run("status");
        Assert.Equal(0, status.Exit);
        Assert.Contains("generator, pause, screenshot, fuzzy, spatial, multitech, actions, treeWatch, snapshot, recorder, uia2", status.Out);

        var validate = Run("validate", "window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]");
        Assert.Equal(0, validate.Exit);
        Assert.Contains("1 match", validate.Out);

        Assert.Equal(0, Run("stop").Exit);
        Assert.True(daemon.WaitForExit(TimeSpan.FromSeconds(10)), "daemon did not stop");
        daemon.WaitForExit(); // flush the stderr reader
        Assert.Equal(0, daemon.ExitCode);
        lock (log)
        {
            Assert.Contains("UI Automation backend: UIA2", log.ToString());
        }
    }

    [Fact]
    public async Task Second_daemon_in_the_session_exits_with_3()
    {
        using var daemon = StartForegroundDaemon();
        daemon.BeginErrorReadLine();
        await WaitForDaemonAsync();

        var second = Run("daemon");
        Assert.Equal(3, second.Exit);
        Assert.Contains("already running", second.Err);
        Assert.Equal(0, Run("status").Exit); // the first one is unaffected

        Assert.Equal(0, Run("stop").Exit);
        Assert.True(daemon.WaitForExit(TimeSpan.FromSeconds(10)), "daemon did not stop");
    }

    [Fact]
    public void Unknown_automation_backend_is_rejected()
    {
        var result = Run("daemon", "--automation", "uia4");
        Assert.NotEqual(0, result.Exit);
        Assert.Contains("uia4", result.Err + result.Out);
        Assert.Equal(1, Run("status").Exit); // nothing started
    }

    public void Dispose()
    {
        Run("stop");
        _app.Dispose();
    }

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    private static void StopDaemon() => CliDesktopTests.StopDaemon();

    /// <summary>Foreground daemon owned by the test (stderr = its log).</summary>
    internal static Process StartForegroundDaemon(params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("daemon");
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    internal static async Task WaitForDaemonAsync()
    {
        var deadline = Stopwatch.StartNew();
        while (Run("status").Exit != 0)
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(15), "daemon did not come up");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}
