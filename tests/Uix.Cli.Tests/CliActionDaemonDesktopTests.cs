using System.Diagnostics;
using System.Text;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S19: <c>uix daemon</c> with the action options. Every daemon here runs on a private pipe with <c>--exit-with</c> (SPEC-PHASE4
/// §14), so none outlives the test and the session's daemon is never touched.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliActionDaemonDesktopTests : IDisposable
{
    private readonly List<(Process Process, StringBuilder Log)> _daemons = [];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-actions", Guid.NewGuid().ToString("N"));
    private readonly string _testHost = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public CliActionDaemonDesktopTests() => Directory.CreateDirectory(_directory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(new[] { "--allow-actions", "--policy", "{empty}" }, "--allow-process")]
    [InlineData(new[] { "--allow-process", "a.exe" }, "--allow-actions")]
    [InlineData(new[] { "--allow-actions", "--allow-process", "*.exe" }, "wildcard")]
    [InlineData(new[] { "--exit-with", "2147483000" }, "--exit-with")]
    public void Invalid_action_options_end_the_start_with_exit_2(string[] options, string expected)
    {
        // An empty policy file, so the user's config.json cannot change the outcome.
        var empty = Path.Combine(_directory, "empty.json");
        File.WriteAllText(empty, """{"actions":{}}""");
        var result = Run(["daemon", "--pipe", PrivatePipe(), .. options.Select(o => o == "{empty}" ? empty : o)]);
        Assert.Equal(2, result.Exit);
        Assert.Contains(expected, result.Err);
    }

    [Fact]
    public async Task Policy_file_errors_are_reported_with_the_key()
    {
        var policy = Path.Combine(_directory, "policy.json");
        await File.WriteAllTextAsync(policy, """{"actions":{"allowedProcesses":["Uix.TestApp.Wpf.exe"],"modez":[]}}""", Ct);
        var result = Run("daemon", "--pipe", PrivatePipe(), "--allow-actions", "--policy", policy);
        Assert.Equal(2, result.Exit);
        Assert.Contains("unknown key 'modez'", result.Err);
    }

    [Fact]
    public async Task Daemon_with_actions_reports_its_policy_and_plans_against_the_test_app()
    {
        using var app = TestAppSession.Launch();
        var pipe = PrivatePipe();
        var audit = Path.Combine(_directory, "actions.log");
        var log = StartDaemon(pipe, "--allow-actions", "--allow-process", "Uix.TestApp.Wpf.exe", "--no-hardware", "--audit-log", audit);
        await WaitForAsync(pipe);

        var status = Run("status", "--pipe", pipe);
        Assert.Equal(0, status.Exit);
        Assert.Contains($@"pipe:    \\.\pipe\{pipe}", status.Out);
        Assert.Contains("actions: enabled for Uix.TestApp.Wpf.exe; modes semantic; sensitive input deny; techs ", status.Out);
        Assert.Contains("web", status.Out[status.Out.IndexOf("; techs ", StringComparison.Ordinal)..], StringComparison.Ordinal); // S29b
        Assert.Contains("actions", status.Out[status.Out.IndexOf("capabilities:", StringComparison.Ordinal)..]);

        await using (var client = await ConnectAsync(pipe))
        {
            var dry = await client.InvokeAsync<ActionResult>(
                UixMethods.ActionClick,
                new ClickParams { Selector = "window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]", DryRun = true },
                Ct);
            Assert.Null(dry.Policy);
            Assert.Equal("uia.invoke", dry.Method);

            // --no-hardware: a right click would need SendInput.
            var right = await Assert.ThrowsAsync<UixRpcException>(() => client.InvokeAsync<ActionResult>(
                UixMethods.ActionClick,
                new ClickParams { Selector = "window[process=\"Uix.TestApp.Wpf.exe\"] >> button[aid=\"ClickTargetButton\"]", Button = MouseButton.Right },
                Ct));
            Assert.Equal(UixErrorCodes.ActionDenied, right.Code);
        }

        Assert.Contains("\"outcome\":\"dryRun\"", await File.ReadAllTextAsync(audit, Ct));
        Assert.Contains("\"reason\":\"modeNotAllowed\"", await File.ReadAllTextAsync(audit, Ct));
        Assert.Contains("actions ENABLED for Uix.TestApp.Wpf.exe; modes semantic", Text(log));
    }

    [Fact]
    public async Task Replace_hands_the_pipe_to_a_daemon_with_actions()
    {
        var pipe = PrivatePipe();
        var first = StartDaemon(pipe);
        await WaitForAsync(pipe);
        Assert.Contains("actions: disabled (read-only)", Run("status", "--pipe", pipe).Out);

        // Without --replace the second start ends with 3, the first keeps running.
        var second = Run("daemon", "--pipe", pipe, "--exit-with", _testHost, "--allow-actions", "--allow-process", "Uix.TestApp.Wpf.exe");
        Assert.Equal(3, second.Exit);

        StartDaemon(pipe, "--allow-actions", "--allow-process", "Uix.TestApp.Wpf.exe", "--replace", "--audit-log", Path.Combine(_directory, "a.log"));
        Assert.True(_daemons[0].Process.WaitForExit(TimeSpan.FromSeconds(10)), "the read-only daemon did not hand over");
        await WaitForAsync(pipe);
        Assert.Contains("actions: enabled for Uix.TestApp.Wpf.exe", Run("status", "--pipe", pipe).Out);
        Assert.Contains("shutdown", Text(first), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Exit_with_ends_the_daemon_with_the_watched_process()
    {
        using var app = TestAppSession.Launch(TestAppKind.WinForms);
        var pipe = PrivatePipe();
        var daemon = Start(pipe, app.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "--allow-actions", "--allow-process", "Uix.TestApp.WinForms.exe",
            "--audit-log", Path.Combine(_directory, "a.log"));
        await WaitForAsync(pipe);

        app.Close();
        Assert.True(daemon.Process.WaitForExit(TimeSpan.FromSeconds(10)), "daemon did not follow --exit-with");
        daemon.Process.WaitForExit();
        Assert.Equal(0, daemon.Process.ExitCode);
        Assert.Contains("--exit-with", Text(daemon.Log));
        Assert.Equal(1, Run("status", "--pipe", pipe).Exit);
    }

    public void Dispose()
    {
        foreach (var (process, _) in _daemons)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }

            process.Dispose();
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string PrivatePipe() => $"uix.test.{Guid.NewGuid():N}";

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    private StringBuilder StartDaemon(string pipe, params string[] options) => Start(pipe, _testHost, options).Log;

    private (Process Process, StringBuilder Log) Start(string pipe, string exitWith, params string[] options)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "daemon", "--pipe", pipe, "--exit-with", exitWith }.Concat(options))
        {
            start.ArgumentList.Add(arg);
        }

        var process = Process.Start(start)!;
        var log = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            lock (log)
            {
                log.AppendLine(e.Data);
            }
        };
        process.BeginErrorReadLine();
        _daemons.Add((process, log));
        return (process, log);
    }

    private static string Text(StringBuilder log)
    {
        lock (log)
        {
            return log.ToString();
        }
    }

    private static async Task WaitForAsync(string pipe)
    {
        var deadline = Stopwatch.StartNew();
        while (Run("status", "--pipe", pipe).Exit != 0)
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(20), "daemon did not come up");
            await Task.Delay(100, Ct);
        }
    }

    private static Task<UixClient> ConnectAsync(string pipe) =>
        UixClient.ConnectAsync(new UixClientOptions { ClientName = "cli-action-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
}
