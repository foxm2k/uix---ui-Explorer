using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Uix.Tests.Shared;
using static Uix.Cli.Tests.CliDesktopTests;

namespace Uix.Cli.Tests;

/// <summary>
/// AK6: <c>tools/smoke.py</c> talks to the real daemon over the named pipe with nothing but the Python standard library –
/// repeatedly, in parallel, with non-ASCII data, and fails cleanly without a daemon. Skipped if no Python 3 is installed.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class SmokeScriptDesktopTests : IDisposable
{
    private const string Button = "window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]";

    private static readonly Lazy<string?> s_python = new(FindPython);
    private readonly TestAppSession _app;

    public SmokeScriptDesktopTests()
    {
        StopDaemon();
        _app = TestAppSession.Launch();
    }

    private static string Script => Path.Combine(RepoPaths.Root, "tools", "smoke.py");

    [Fact]
    public void Hello_and_validate_work_repeatedly_over_the_pipe()
    {
        StartDaemon();
        for (var i = 0; i < 10; i++)
        {
            var result = Python(Script, Button);
            Assert.True(result.Exit == 0, $"run {i}: exit {result.Exit}: {result.Err}");
            Assert.Contains("\"capabilities\": [\"picker\", \"tree\", \"properties\", \"selectors\", \"highlight\", \"generator\", \"pause\", \"screenshot\", \"fuzzy\", \"spatial\", \"multitech\", \"actions\", \"treeWatch\", \"snapshot\", \"recorder\"]", result.Out);
            Assert.Contains("count: 1", result.Out);
            Assert.Contains("button \"Click me\" e:", result.Out);
            Assert.Contains("\"aid\": \"ClickTargetButton\"", result.Out);
        }
    }

    [Fact]
    public async Task Parallel_clients_each_get_their_own_answers()
    {
        StartDaemon();
        var runs = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Python(Script, Button))));
        Assert.All(runs, r =>
        {
            Assert.True(r.Exit == 0, $"exit {r.Exit}: {r.Err}");
            Assert.Contains("count: 1", r.Out);
        });
    }

    [Fact]
    public void Non_ascii_selectors_and_results_round_trip()
    {
        StartDaemon();
        var result = Python(Script, "window[process=\"Uix.TestApp.Wpf.exe\"] >> listitem[name*=\"äöü ß\"]");
        Assert.True(result.Exit == 0, result.Err);
        Assert.Contains("count: 1", result.Out);
        Assert.Contains("listitem \"Ümlaut-Eintrag äöü ß\"", result.Out);
    }

    [Fact]
    public void Rpc_errors_are_reported_with_their_code()
    {
        StartDaemon();
        var result = Python(Script, "window button");
        Assert.Equal(1, result.Exit);
        Assert.Contains("selector.validate failed", result.Err);
        Assert.Contains("-32001", result.Err);
        Assert.Contains("hello:", result.Out); // the connection itself worked
    }

    [Fact]
    public void Without_daemon_the_script_fails_cleanly()
    {
        RequirePython();
        StopDaemon();
        var result = Python(Script);
        Assert.Equal(1, result.Exit);
        Assert.StartsWith("smoke.py:", result.Err.TrimStart());
    }

    [Fact]
    public async Task A_server_that_never_answers_ends_at_the_deadline()
    {
        RequirePython();
        var pipe = $"uix.smoke-test.{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accepted = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        var result = PythonWithEnvironment(new() { ["UIX_PIPE"] = pipe, ["UIX_SMOKE_DEADLINE"] = "2" }, Script);
        Assert.Equal(1, result.Exit);
        Assert.Contains("smoke.py: no answer within 2 s", result.Err);
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));
        await accepted; // it really connected and then waited
    }

    [Fact]
    public async Task An_error_without_id_is_reported_instead_of_waiting()
    {
        RequirePython();
        var pipe = $"uix.smoke-test.{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var answer = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            await reader.ReadLineAsync(); // the hello request
            var reply = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error"}}""" + "\n");
            await server.WriteAsync(reply);
            await server.FlushAsync();
        });

        var result = PythonWithEnvironment(new() { ["UIX_PIPE"] = pipe, ["UIX_SMOKE_DEADLINE"] = "10" }, Script);
        Assert.Equal(1, result.Exit);
        Assert.Contains("system.hello failed", result.Err);
        Assert.Contains("-32700", result.Err);
        await answer;
    }

    private static CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    public void Dispose()
    {
        _app.Dispose();
        Run("stop");
    }

    private static void StartDaemon()
    {
        RequirePython();
        Assert.Equal(0, Run("tree", "--depth", "0").Exit); // auto-starts the current build
    }

    private static void RequirePython()
    {
        if (s_python.Value is null)
        {
            Assert.Skip("Python 3 is not installed (python / py -3 not found on PATH).");
        }
    }

    private static CliResult Python(params string[] args) => PythonWithEnvironment([], args);

    private static CliResult PythonWithEnvironment(Dictionary<string, string> environment, params string[] args)
    {
        var (exe, prefix) = s_python.Value!.Split('|') is [var e, var p] ? (e, p) : (s_python.Value!, "");
        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = RepoPaths.Root,
        };
        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        if (prefix.Length > 0)
        {
            start.ArgumentList.Add(prefix);
        }

        // -I: isolated mode (no user site-packages, no PYTHON* variables): really only the standard library.
        start.ArgumentList.Add("-I");
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            Assert.Fail("smoke.py did not exit within 30 s");
        }

        return new CliResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    /// <returns><c>"python"</c>, <c>"py|-3"</c> or <c>null</c>.</returns>
    private static string? FindPython()
    {
        foreach (var candidate in new[] { "python", "py|-3" })
        {
            var parts = candidate.Split('|');
            try
            {
                var start = new ProcessStartInfo(parts[0]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in parts.Skip(1).Append("--version"))
                {
                    start.ArgumentList.Add(arg);
                }

                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                if (process.WaitForExit(TimeSpan.FromSeconds(10)) && process.ExitCode == 0 && output.Contains("Python 3", StringComparison.Ordinal))
                {
                    return candidate;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed
            }
        }

        return null;
    }
}
