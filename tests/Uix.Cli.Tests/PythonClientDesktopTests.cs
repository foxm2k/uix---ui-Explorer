using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;
using static Uix.Cli.Tests.CliDesktopTests;

namespace Uix.Cli.Tests;

/// <summary>
/// S13 (AK-P1) end to end: <c>python/tests/test_desktop.py</c> auto-starts the real daemon of this build (<c>UIX_EXE</c>),
/// waits for and validates TestApp elements, uses fuzzy and anchor selectors, takes a screenshot and gets typed exceptions.
/// Skipped without Python 3.11+.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class PythonClientDesktopTests : IDisposable
{
    private readonly TestAppSession _app;

    public PythonClientDesktopTests()
    {
        StopDaemon();
        _app = TestAppSession.Launch();
    }

    [Fact]
    public void Python_script_against_the_TestApp_with_autostart()
    {
        PythonRunner.Require();
        Assert.Equal(1, Run("status").Exit); // no daemon: the Python client has to start it

        var result = PythonRunner.Unittest(["tests.test_desktop"], new Dictionary<string, string?>
        {
            ["UIX_TEST_DESKTOP"] = "1",
            ["UIX_EXE"] = RepoPaths.UixExe,
        }, timeout: TimeSpan.FromMinutes(2));
        Assert.Contains("test_script_against_the_testapp", result.Err);

        // The daemon the client started keeps running after the script (like for the CLI and the Inspector).
        Assert.Equal(0, Run("status").Exit);
    }

    public void Dispose()
    {
        _app.Dispose();
        Run("stop");
    }

    private static CliResult Run(params string[] args) => CliDesktopTests.Uix(args);
}
