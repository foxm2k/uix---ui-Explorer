using System.Diagnostics;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;

namespace Uix.Python.Tests;

/// <summary>
/// AK-P3 (SPEC-PHASE4 §12, S22): <c>python/tests/pytest_actions</c> runs through the opt-in pytest plugin's
/// <c>uix_actions</c> fixture – a private daemon of this build with actions (own pipe, <c>--exit-with</c> the pytest process,
/// <c>--no-hardware</c>), allowlisted only for the WPF and the MSAA TestApp – and acts semantically on UIA and MSAA.
/// Skipped without Python 3.11+ and pytest.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class PythonActionDesktopTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-python-act", Guid.NewGuid().ToString("N"));

    public PythonActionDesktopTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AK_P3_pytest_drives_uia_and_msaa_through_a_private_action_daemon()
    {
        PythonRunner.RequireModule("pytest");
        var wpfLog = Path.Combine(_directory, "wpf.log");
        var msaaLog = Path.Combine(_directory, "msaa.log");
        using var wpf = TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{wpfLog}\"");
        using var msaa = TestAppSession.Launch(TestAppKind.Msaa, $"--actions --action-log \"{msaaLog}\" --position 1400,140");

        var result = PythonRunner.Run(
            ["-m", "pytest", "tests/pytest_actions", "-v", "-p", "no:cacheprovider",
             "--uix-exe", RepoPaths.UixExe,
             "--uix-allow-process", "Uix.TestApp.Wpf.exe", "--uix-allow-process", "Uix.TestApp.Msaa.exe"],
            new Dictionary<string, string?> { ["UIX_TEST_WPF_LOG"] = wpfLog, ["UIX_TEST_MSAA_LOG"] = msaaLog },
            timeout: TimeSpan.FromMinutes(3));
        Assert.True(result.Exit == 0, result.Output);
        Assert.Contains("5 passed", result.Out);

        // The fixture's daemon (pipe uix.pytest.<guid>) ended with the run: stopped at session end, --exit-with as the safety net.
        await Wait.UntilAsync(() => !FixtureDaemons().Any(), TimeSpan.FromSeconds(10), "the uix_actions daemon should have ended");
    }

    /// <summary>Daemons started by the <c>uix_actions</c> fixture (identified by their pipe, not by timing).</summary>
    private static IEnumerable<ProcessTable.Entry> FixtureDaemons() =>
        ProcessTable.Query("uix.exe").Where(p => p.CommandLine.Contains("--pipe uix.pytest.", StringComparison.Ordinal) && IsRunning(p.ProcessId));

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
