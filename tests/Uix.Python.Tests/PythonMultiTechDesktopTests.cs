using System.Diagnostics;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;

namespace Uix.Python.Tests;

/// <summary>
/// AK-X1 from Python (S18): <c>python/tests/test_multitech.py</c> auto-starts the real daemon of this build (<c>UIX_EXE</c>)
/// and uses cross-tech selectors over real drivers – UIA into MSAA/IAccessible2 (MSAA TestApp) and, with a JDK, UIA into
/// the Java Access Bridge (Swing TestApp) in the same session. Skipped without Python 3.11+ (and the Java part without a JDK).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class PythonMultiTechDesktopTests : IDisposable
{
    private const string Module = "tests.test_multitech.MultiTechTests";

    public PythonMultiTechDesktopTests() => StopDaemon();

    public void Dispose() => StopDaemon();

    [Fact]
    public void Python_uses_cross_tech_selectors_into_msaa()
    {
        PythonRunner.Require();
        using var msaa = TestAppSession.Launch(TestAppKind.Msaa);
        var result = PythonRunner.Unittest([$"{Module}.test_uia_into_msaa"], Environment(), timeout: TimeSpan.FromMinutes(2));
        Assert.Contains("test_uia_into_msaa", result.Err);
    }

    [Fact]
    public void Python_uses_msaa_and_java_in_one_session()
    {
        PythonRunner.Require();
        SwingTestApp.SkipUnlessAvailable();
        using var msaa = TestAppSession.Launch(TestAppKind.Msaa);
        using var swing = SwingTestApp.Launch();
        var environment = new Dictionary<string, string?>(Environment()) { ["UIX_TEST_JAVA_WINDOW"] = swing.Selector };
        var result = PythonRunner.Unittest([$"{Module}.test_uia_into_msaa", $"{Module}.test_uia_into_java"], environment, timeout: TimeSpan.FromMinutes(2));
        Assert.Contains("test_uia_into_java", result.Err);
    }

    private static Dictionary<string, string?> Environment() => new()
    {
        ["UIX_TEST_MULTITECH"] = "1",
        ["UIX_EXE"] = RepoPaths.UixExe,
    };

    /// <summary>No daemon may run: the Python client starts the one of this build (and nothing of an older build answers).</summary>
    private static void StopDaemon()
    {
        Uix("stop");
        var deadline = Stopwatch.StartNew();
        while (Uix("status") == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(100);
        }
    }

    private static int Uix(string command)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe, [command])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit(TimeSpan.FromSeconds(30));
        return process.ExitCode;
    }
}
