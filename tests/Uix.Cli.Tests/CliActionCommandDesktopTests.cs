using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S22 (SPEC-PHASE4 §8): <c>uix click/type/send-keys/invoke/select/focus</c> as a real <c>uix.exe</c> against private action
/// daemons (<c>--no-hardware</c>, <c>--exit-with</c> the test host) and the WPF TestApp: exit codes 0/1/2/4, <c>--dry-run</c>,
/// <c>--json</c>, <c>--text-stdin</c> (the text in no output, audit or log: AK-G3) and no autostart for actions (E2).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliActionCommandDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string Secret = "S3cr3t-Cli-Pa55";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-cmd", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public CliActionCommandDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    [Fact]
    public void Action_commands_never_start_a_daemon()
    {
        foreach (var command in new[] { "click", "invoke", "focus" })
        {
            var result = Run(null, command, Wpf + "button[aid=\"InvokeButton\"]");
            Assert.Equal(1, result.Exit);
            Assert.Contains("DaemonNotRunning", result.Err, StringComparison.Ordinal);
            Assert.Contains("never start one", result.Err, StringComparison.Ordinal);
            Assert.Contains("uix daemon --allow-actions --allow-process", result.Err, StringComparison.Ordinal);
        }

        var typed = Run(Secret, "type", "e:1", "--text-stdin", "--pipe", "uix.test.none." + Guid.NewGuid().ToString("N"));
        Assert.Equal(1, typed.Exit);
        Assert.Contains("--pipe uix.test.none.", typed.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, typed.Out + typed.Err, StringComparison.Ordinal);

        var json = Run(null, "click", "e:1", "--json");
        Assert.Equal(1, json.Exit);
        Assert.Equal("DaemonNotRunning", JsonDocument.Parse(json.Out).RootElement.GetProperty("error").GetProperty("name").GetString());

        // Nothing was started: no uix.exe has one of these CLI processes as its parent (an autostart would be one).
        Assert.DoesNotContain(ProcessTable.Query("uix.exe"), p => s_started.Contains(p.ParentProcessId));
    }

    [Fact]
    public async Task Actions_against_the_wpf_test_app()
    {
        var (app, log) = LaunchWpf();
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        var pipe = daemon.Pipe;

        var click = Run(null, "click", Wpf + "button[aid=\"InvokeButton\"]", "--pipe", pipe);
        Assert.True(click.Exit == 0, click.Err);
        Assert.Matches("""^clicked e:\d+ button "Invoke me" \(uia\.invoke, waited \d+ ms\)""", click.Out.Trim());
        await log.WaitForAsync("click InvokeButton");

        var dry = Run(null, "invoke", Wpf + "button[aid=\"InvokeButton\"]", "--dry-run", "--pipe", pipe);
        Assert.True(dry.Exit == 0, dry.Err);
        Assert.StartsWith("dry run: invoke e:", dry.Out, StringComparison.Ordinal);
        Assert.EndsWith("policy ok", dry.Out.Trim(), StringComparison.Ordinal);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(log.Lines(), l => l == "click InvokeButton");

        // --text-stdin: the text is in no argument and in no output.
        var typed = Run(Secret + "\r\n", "type", Wpf + "edit[aid=\"TextInput\"]", "--text-stdin", "--pipe", pipe);
        Assert.True(typed.Exit == 0, typed.Err);
        Assert.StartsWith($"typed {Secret.Length} chars into e:", typed.Out, StringComparison.Ordinal);
        Assert.Contains("verified", typed.Out, StringComparison.Ordinal);
        var appended = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", "!", "--append", "--pipe", pipe);
        Assert.True(appended.Exit == 0, appended.Err);
        Assert.Equal(Secret + "!", app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);
        var focus = Run(null, "focus", Wpf + "edit[aid=\"TextInput\"]", "--json", "--pipe", pipe);
        Assert.True(focus.Exit == 0, focus.Err);
        var focusedId = JsonDocument.Parse(focus.Out).RootElement.GetProperty("target").GetProperty("elementId").GetString()!;
        var byId = Run(null, "focus", focusedId, "--pipe", pipe); // e:N as the target
        Assert.True(byId.Exit == 0, byId.Err);
        Assert.StartsWith($"focused {focusedId} edit", byId.Out, StringComparison.Ordinal);

        // Review finding (S22): no response files – "@text" is typed literally, even if a file of that name exists, and is never echoed.
        var responseFile = Path.Combine(_directory, Secret);
        File.WriteAllText(responseFile, "from-the-file");
        var at = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", "@" + responseFile, "--pipe", pipe);
        Assert.True(at.Exit == 0, at.Err);
        Assert.Equal("@" + responseFile, app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);
        var dashed = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", "--pipe", pipe, "--", "-h " + Secret);
        Assert.True(dashed.Exit == 0, dashed.Err);
        Assert.Equal("-h " + Secret, app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);
        // An unquoted text becomes extra tokens: the parse error names none of them.
        var unquoted = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", "first", Secret, "--pipe", pipe);
        Assert.Equal(1, unquoted.Exit);
        Assert.StartsWith("uix type: invalid arguments (not shown", unquoted.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, at.Out + at.Err + dashed.Out + dashed.Err + unquoted.Out + unquoted.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("first", unquoted.Err, StringComparison.Ordinal);

        var select = Run(null, "select", Wpf + "combobox[aid=\"ModeCombo\"]", "--item-text", "Experte", "--pipe", pipe);
        Assert.True(select.Exit == 0, select.Err);
        await log.WaitForAsync("select ModeCombo=Experte");
        Assert.Equal(0, Run(null, "select", Wpf + "list[aid=\"ChoiceList\"]", "--nth", "2", "--pipe", pipe).Exit);
        await log.WaitForAsync("select ChoiceList=Beta");
        Assert.Equal(0, Run(null, "select", Wpf + "list[aid=\"ChoiceList\"]", "--item", "Delta", "--add", "--pipe", pipe).Exit);
        await log.WaitForAsync("select ChoiceList=Beta,Delta");

        // Exit 2: not actionable (ambiguous names the matches; --json carries the error data).
        var ambiguous = Run(null, "click", Wpf + "button[name=\"Doppelt\"]", "--timeout", "0", "--pipe", pipe);
        Assert.Equal(2, ambiguous.Exit);
        Assert.StartsWith("uix: NotActionable (ambiguous; ", ambiguous.Err, StringComparison.Ordinal);
        Assert.Contains("\"Doppelt\"  aid=DuplicateA", ambiguous.Err, StringComparison.Ordinal);
        Assert.Contains("aid=DuplicateB", ambiguous.Err, StringComparison.Ordinal);
        var ambiguousJson = Run(null, "click", Wpf + "button[name=\"Doppelt\"]", "--timeout", "0", "--json", "--pipe", pipe);
        Assert.Equal(2, ambiguousJson.Exit);
        var error = JsonDocument.Parse(ambiguousJson.Out).RootElement.GetProperty("error");
        Assert.Equal(-32011, error.GetProperty("code").GetInt32());
        Assert.Equal("ambiguous", error.GetProperty("data").GetProperty("reason").GetString());
        Assert.True(error.GetProperty("data").GetProperty("count").GetInt32() >= 2);

        // Exit 4: the protected field is refused, the secret appears nowhere.
        var secret = Run(Secret, "type", Wpf + "edit[aid=\"PasswordInput\"]", "--text-stdin", "--secret", "--pipe", pipe);
        Assert.Equal(4, secret.Exit);
        Assert.StartsWith("uix: ActionDenied (sensitiveTarget", secret.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("password", StringComparison.Ordinal));
        // --no-hardware: key chords have no semantic way.
        var keys = Run(null, "send-keys", Wpf + "edit[aid=\"KeyTarget\"]", "Ctrl+A", "--pipe", pipe);
        Assert.Equal(4, keys.Exit);
        Assert.Contains("modeNotAllowed", keys.Err, StringComparison.Ordinal);

        // Exit 1: local argument errors, never with the text.
        var both = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", Secret, "--text-stdin", "--pipe", pipe);
        Assert.Equal(1, both.Exit);
        var none = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", "--pipe", pipe);
        Assert.Equal(1, none.Exit);
        var replaceAppend = Run(null, "type", Wpf + "edit[aid=\"TextInput\"]", Secret, "--replace", "--append", "--pipe", pipe);
        Assert.Equal(1, replaceAppend.Exit);
        Assert.DoesNotContain(Secret, both.Err + none.Err + replaceAppend.Err, StringComparison.Ordinal);

        Assert.DoesNotContain(Secret, typed.Out + typed.Err + secret.Out + secret.Err + daemon.Audit() + daemon.Log, StringComparison.Ordinal);
        Assert.Contains("\"outcome\":\"executed\"", daemon.Audit(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_only_daemon_refuses_with_exit_4_and_the_start_command()
    {
        LaunchWpf();
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));

        var click = Run(null, "click", Wpf + "button[aid=\"InvokeButton\"]", "--pipe", daemon.Pipe);
        Assert.Equal(4, click.Exit);
        Assert.StartsWith("uix: ActionsDisabled", click.Err, StringComparison.Ordinal);
        Assert.Contains("uix daemon --allow-actions", click.Err, StringComparison.Ordinal);

        var dry = Run(null, "click", Wpf + "button[aid=\"InvokeButton\"]", "--dry-run", "--pipe", daemon.Pipe);
        Assert.Equal(4, dry.Exit);
        Assert.Contains("policy: actionsDisabled (the real action would be refused)", dry.Out, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            try
            {
                _resources[i].Dispose();
            }
            catch (Exception ex)
            {
                TestContext.Current.SendDiagnosticMessage($"cleanup: {ex.Message}");
            }
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private (TestAppSession App, ActionLogFile Log) LaunchWpf()
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"wpf-{Guid.NewGuid():N}.log"));
        var app = Own(TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log.Path}\""));
        return (app, log);
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    /// <summary><c>uix.exe</c> with an optional stdin text (UTF-8, then closed).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentBag<int> s_started = [];

    private static CliDesktopTests.CliResult Run(string? stdin, params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        s_started.Add(process.Id);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
        }

        process.StandardInput.Close();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            Assert.Fail($"uix {string.Join(' ', args)} did not exit within 30 s");
        }

        return new CliDesktopTests.CliResult(process.ExitCode, stdout.Result, stderr.Result);
    }
}
