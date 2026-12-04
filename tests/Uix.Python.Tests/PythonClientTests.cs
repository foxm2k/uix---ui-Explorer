using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;

namespace Uix.Python.Tests;

/// <summary>
/// S13: the Python client (<c>python/</c>) – its <c>unittest</c> suites run in a Python child process against hosts started
/// here: nothing (offline), <see cref="PythonTestDaemon"/> (real RPC host, fake platform), <see cref="MuteDaemon"/> (never
/// answers), the opt-in pytest plugin, and a wheel installed into a fresh venv (AK-P1). No desktop access; the end-to-end
/// test against the TestApp is <c>PythonClientDesktopTests</c> in <c>Uix.Cli.Tests</c>. Skipped without Python 3.11+.
/// </summary>
public sealed class PythonClientTests
{
    [Fact]
    public void Generated_types_errors_discovery_and_autostart_without_a_daemon() =>
        PythonRunner.Unittest(["tests.test_types", "tests.test_discovery"]);

    [Fact]
    public async Task Client_against_the_test_daemon()
    {
        PythonRunner.Require();
        await using var daemon = new PythonTestDaemon();
        var result = PythonRunner.Unittest(["tests.test_fake_daemon"], new Dictionary<string, string?> { ["UIX_TEST_PIPE"] = daemon.PipeName });
        Assert.Contains("test_cancel_event_returns_within_100_ms", result.Err);

        // $/cancelRequest reached the daemon: client-side timeout and cancel event, closed clients and abandoned
        // calls all ended the hung tree.ancestors on the daemon side.
        await Wait.UntilAsync(() => daemon.CancelledHangs >= 4, TimeSpan.FromSeconds(5),
            $"hung calls should be cancelled on the daemon (got {daemon.CancelledHangs})\n{daemon.LogText}");
    }

    /// <summary>
    /// S22 (SPEC-PHASE4 §10): <c>click</c>/<c>type_text</c>/… with typed action errors against the real daemon RPC host with
    /// the action pipeline and a fake driver; a second host is read-only. The secret never reaches the audit or the log.
    /// </summary>
    [Fact]
    public async Task Action_methods_against_the_action_pipeline()
    {
        PythonRunner.Require();
        const string secret = "S3cr3t-Py-Pa55";
        await using var daemon = new ActionHarness(ActionHarness.Allow("fake.exe", "other.exe"));
        daemon.Driver.Configure(daemon.Node("e:103"), s => s.Editable = true);
        daemon.Driver.Configure(daemon.Node("e:104"), s => { s.Editable = true; s.Sensitive = true; });
        await using var readOnly = new ActionHarness(ActionPolicy.Disabled);
        PythonRunner.Unittest(["tests.test_actions"], new Dictionary<string, string?>
        {
            ["UIX_TEST_ACTION_PIPE"] = daemon.Pipe,
            ["UIX_TEST_READONLY_PIPE"] = readOnly.Pipe,
            ["UIX_TEST_SECRET"] = secret,
        });

        var typed = daemon.Driver.Executed.Where(e => e.Request.Text is not null).ToArray();
        Assert.Equal(secret, Assert.Single(typed).Request.Text);
        Assert.Empty(readOnly.Driver.Executed);
        Assert.DoesNotContain(secret, daemon.AuditText + daemon.DaemonLog + readOnly.AuditText + readOnly.DaemonLog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_calls_return_at_once_even_if_the_daemon_never_answers()
    {
        PythonRunner.Require();
        await using var mute = new MuteDaemon(answerHello: true);
        await using var silent = new MuteDaemon(answerHello: false);
        PythonRunner.Unittest(["tests.test_mute_daemon"], new Dictionary<string, string?>
        {
            ["UIX_TEST_MUTE_PIPE"] = mute.PipeName,
            ["UIX_TEST_SILENT_PIPE"] = silent.PipeName,
        });

        var received = mute.Received.ToArray();
        Assert.Equal("system.hello", received[0]);
        Assert.True(received.Count(m => m == "$/cancelRequest") >= 2, string.Join(", ", received));
        Assert.Contains("$/cancelRequest", silent.Received); // the timed-out system.hello
    }

    [Fact]
    public async Task Opt_in_pytest_plugin()
    {
        PythonRunner.RequireModule("pytest");
        await using var daemon = new PythonTestDaemon();
        var result = PythonRunner.Run(["-m", "pytest", "tests/pytest_suite", "-v", "-p", "no:cacheprovider", "--uix-pipe", daemon.PipeName]);
        Assert.True(result.Exit == 0, result.Output);
        Assert.Contains("5 passed", result.Out);
    }

    /// <summary>AK-P1: the wheel installs into a fresh venv with nothing else (no index, no dependencies) and works there.</summary>
    [Fact]
    public async Task Package_installs_into_a_fresh_venv_without_other_packages()
    {
        PythonRunner.RequireModule("setuptools");
        var temp = Directory.CreateTempSubdirectory("uix-python-");
        try
        {
            // Build from a copy: setuptools writes build/ and *.egg-info next to the sources.
            var source = Path.Combine(temp.FullName, "src-copy");
            CopyPackage(PythonRunner.PackageDir, source);
            var wheels = Path.Combine(temp.FullName, "wheels");
            var build = PythonRunner.Run(["-m", "pip", "wheel", "--no-deps", "--no-build-isolation", "--no-index", "-w", wheels, source],
                timeout: TimeSpan.FromMinutes(3));
            Assert.True(build.Exit == 0, build.Output);
            var wheel = Assert.Single(Directory.GetFiles(wheels, "uix_client-*.whl"));

            var venv = Path.Combine(temp.FullName, "venv");
            var create = PythonRunner.Run(["-m", "venv", venv], timeout: TimeSpan.FromMinutes(3));
            Assert.True(create.Exit == 0, create.Output);
            var venvPython = Path.Combine(venv, "Scripts", "python.exe");
            var install = PythonRunner.Run(["-m", "pip", "install", "--no-index", "--disable-pip-version-check", wheel],
                executable: venvPython, timeout: TimeSpan.FromMinutes(3));
            Assert.True(install.Exit == 0, install.Output);

            var packages = PythonRunner.Run(["-m", "pip", "list", "--format=freeze", "--disable-pip-version-check"], executable: venvPython);
            var names = packages.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split("==")[0].ToLowerInvariant()).Order().ToArray();
            // Python 3.11 venvs also seed setuptools; anything else would be a runtime dependency.
            Assert.Equal(["uix-client"], names.Except(["pip", "setuptools"]));

            await using var daemon = new PythonTestDaemon();
            var environment = new Dictionary<string, string?> { ["UIX_TEST_INSTALLED"] = "1", ["UIX_TEST_PIPE"] = daemon.PipeName };
            var where = PythonRunner.Run(["-c", "import uix, sys; print(uix.__file__); print(sorted(m for m in sys.modules if m.split('.')[0] not in sys.stdlib_module_names))"],
                environment, executable: venvPython);
            Assert.True(where.Exit == 0, where.Output);
            Assert.Contains(Path.Combine(venv, "Lib", "site-packages", "uix"), where.Out, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pytest", where.Out); // importing uix pulls in nothing outside the standard library and uix
            PythonRunner.Unittest(["tests.test_types", "tests.test_fake_daemon"], environment, executable: venvPython);
        }
        finally
        {
            try
            {
                temp.Delete(recursive: true);
            }
            catch (IOException)
            {
                // a virus scanner may still hold a file; the temp folder is cleaned up eventually
            }
        }
    }

    private static void CopyPackage(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(p => p is "__pycache__" or "build" or ".pytest_cache" || p.EndsWith(".egg-info", StringComparison.Ordinal)))
            {
                continue;
            }

            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
