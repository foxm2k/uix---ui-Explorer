using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// End-to-end: the real <c>uix.exe</c> against the real daemon of this session (auto-started, current build) and the
/// TestApps. Read-only commands only – <c>uix pick</c> is not automated because its global hooks would swallow the
/// user's next click (picker logic is covered by <c>DaemonRpcTests</c> with a fake platform).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliDesktopTests : IDisposable
{
    private static readonly TimeSpan HangDuration = TimeSpan.FromSeconds(8);

    private readonly string _hangEvent = $@"Local\Uix.CliTests.Hang.{Guid.NewGuid():N}";
    private readonly EventWaitHandle _hang;
    private readonly TestAppSession _app;

    public CliDesktopTests()
    {
        StopDaemon();

        _hang = new EventWaitHandle(false, EventResetMode.AutoReset, _hangEvent);
        _app = TestAppSession.Launch(TestAppKind.Wpf, $"--hang-event {_hangEvent} --hang-ms {(int)HangDuration.TotalMilliseconds}");
    }

    [Fact]
    public void Status_reflects_the_auto_started_daemon()
    {
        var before = Uix("status");
        Assert.Equal(1, before.Exit);
        Assert.Contains("not running", before.Out);

        var tree = Uix("tree", "--depth", "0");
        Assert.Equal(0, tree.Exit);
        Assert.Contains("starting daemon", tree.Err);

        var after = Uix("status");
        Assert.Equal(0, after.Exit);
        Assert.Contains("capabilities: picker, tree, properties, selectors, highlight, generator, pause, screenshot, fuzzy, spatial", after.Out);
    }

    [Fact]
    public void Tree_filtered_by_process_shows_the_TestApp()
    {
        var result = Uix("tree", "--process", "Uix.TestApp.Wpf.exe", "--depth", "3", "--limit", "20");
        Assert.Equal(0, result.Exit);
        Assert.Contains("window  \"Uix TestApp (WPF)\"  aid=MainWindow", result.Out);
        Assert.Contains("button  \"Click me\"  aid=ClickTargetButton", result.Out);
        Assert.Contains("aid=BigList", result.Out);
        Assert.Contains("more (use --limit)", result.Out);
        Assert.DoesNotContain("Code.exe", result.Out); // other top-level windows are filtered out
    }

    [Fact]
    public void Tree_json_is_one_object_per_line()
    {
        var result = Uix("tree", "--json", "--depth", "1");
        Assert.Equal(0, result.Exit);
        var lines = result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(lines.Length > 2);
        var nodes = lines.Select(l => JsonDocument.Parse(l).RootElement).ToArray();
        Assert.Equal(0, nodes[0].GetProperty("depth").GetInt32());
        Assert.Equal("#32769", nodes[0].GetProperty("node").GetProperty("class").GetString());
        Assert.Contains(nodes, n => n.GetProperty("depth").GetInt32() == 1 &&
                                    n.GetProperty("node").GetProperty("pid").GetInt32() == _app.ProcessId);
    }

    [Fact]
    public void At_path_and_props_describe_the_same_element()
    {
        var id = ElementIdAt("ClickTargetButton");

        var path = Uix("path", id);
        Assert.Equal(0, path.Exit);
        var lines = path.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("class=#32769", lines[0]);
        Assert.StartsWith("  window  \"Uix TestApp (WPF)\"", lines[1].TrimEnd('\r'));
        Assert.Contains($"aid=ClickTargetButton", lines[^1]);
        Assert.EndsWith(id, lines[^1].TrimEnd('\r'));

        var props = Uix("props", id);
        Assert.Equal(0, props.Exit);
        Assert.Matches(@"(?m)^AutomationId\s+ClickTargetButton\r?$", props.Out);
        Assert.Matches(@"(?m)^ControlType\s+button\r?$", props.Out);
        Assert.Matches(@"(?m)^patterns: .*\bInvoke\b", props.Out);

        var json = Uix("props", id, "--json");
        using var doc = JsonDocument.Parse(json.Out);
        Assert.Contains(doc.RootElement.GetProperty("properties").EnumerateArray(),
            p => p.GetProperty("name").GetString() == "Name" && p.GetProperty("value").GetString() == "Click me");
    }

    [Fact]
    public void Toggle_state_is_reported_as_enum_name()
    {
        var props = Uix("props", ElementIdAt("NewsletterCheckBox"));
        Assert.Matches(@"(?m)^Toggle\.ToggleState\s+Off\r?$", props.Out);
    }

    [Fact]
    public void Closed_app_yields_ElementStale_and_bad_ids_InvalidParams()
    {
        using var winForms = TestAppSession.Launch(TestAppKind.WinForms);
        var tree = Uix("tree", "--process", "Uix.TestApp.WinForms.exe", "--depth", "1", "--json");
        var window = tree.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonDocument.Parse(l).RootElement)
            .Single(n => n.GetProperty("depth").GetInt32() == 1)
            .GetProperty("node").GetProperty("elementId").GetString()!;
        Assert.Equal(0, Uix("tree", "--root", window, "--depth", "1").Exit);

        winForms.Close();

        var first = Uix("props", window);
        Assert.Equal(1, first.Exit);
        Assert.Contains("ElementStale: The element is no longer available", first.Err);
        var second = Uix("tree", "--root", window);
        Assert.Equal(1, second.Exit);
        Assert.Contains("ElementStale: Unknown or expired elementId", second.Err);

        var bogus = Uix("props", "bogus");
        Assert.Equal(1, bogus.Exit);
        Assert.Contains("InvalidParams: elementId 'bogus' is malformed", bogus.Err);

        Assert.Equal(0, Uix("status").Exit); // the daemon survived
    }

    [Fact]
    public async Task Hung_app_yields_Timeout_while_the_rest_of_the_tree_stays_responsive()
    {
        var id = ElementIdAt("ClickTargetButton");
        _hang.Set();
        await Task.Delay(300, TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        var props = Task.Run(() => Uix("props", id), TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        // The UIA worker is serialised (ARCHITECTURE §6): a request for other apps waits until the hung call hits the
        // UIA transaction timeout (5 s), then succeeds. Open point: one worker per target process (see §9).
        var treeTime = Stopwatch.StartNew();
        var tree = Uix("tree", "--depth", "1");
        Assert.Equal(0, tree.Exit);
        Assert.True(treeTime.Elapsed < TimeSpan.FromSeconds(7), $"tree took {treeTime.Elapsed.TotalSeconds:0.0}s while another app hung");

        var result = await props;
        Assert.Equal(1, result.Exit);
        Assert.Contains("Timeout:", result.Err);
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(3), HangDuration);

        // After the hang the same id works again.
        await Wait.UntilAsync(() => Uix("props", id).Exit == 0, HangDuration + TimeSpan.FromSeconds(10), "element should recover");
    }

    public void Dispose()
    {
        _app.Dispose();
        _hang.Dispose();
        Uix("stop");
    }

    /// <summary>A daemon from an older build may still run: stop it so the commands auto-start the current one.</summary>
    internal static void StopDaemon()
    {
        Uix("stop");
        var deadline = Stopwatch.StartNew();
        while (Uix("status").Exit == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(100);
        }
    }

    /// <summary>S14: <c>--tech</c> reaches the daemon; <c>uix status</c> names the multi-tech capability.</summary>
    [Fact]
    public void At_with_tech_is_strict_and_status_reports_multitech()
    {
        var bounds = _app.BoundsOf("ClickTargetButton");
        var x = bounds.Center.X.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var y = bounds.Center.Y.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var uia = Uix("at", x, y, "--tech", "uia");
        Assert.Equal(0, uia.Exit);
        Assert.Contains("aid=ClickTargetButton", uia.Out);

        var unknown = Uix("at", x, y, "--tech", "nope");
        Assert.Equal(1, unknown.Exit);
        Assert.Contains("UnsupportedTech", unknown.Err);
        Assert.Contains("'nope'", unknown.Err);

        // S17: java exists (ready with the Access Bridge DLL); over a WPF window it is strict and finds nothing.
        var java = Uix("at", x, y, "--tech", "java");
        Assert.Equal(1, java.Exit);
        Assert.True(java.Err.Contains("No java element", StringComparison.Ordinal) || java.Err.Contains("UnsupportedTech", StringComparison.Ordinal), java.Err);

        Assert.Contains("multitech", Uix("status").Out);
    }

    private string ElementIdAt(string automationId)
    {
        var bounds = _app.BoundsOf(automationId);
        var result = Uix("at", bounds.Center.X.ToString(System.Globalization.CultureInfo.InvariantCulture),
            bounds.Center.Y.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json");
        Assert.Equal(0, result.Exit);
        var node = JsonDocument.Parse(result.Out).RootElement.GetProperty("node");
        Assert.Equal(automationId, node.GetProperty("aid").GetString());
        Assert.Equal(_app.ProcessId, node.GetProperty("pid").GetInt32());
        return node.GetProperty("elementId").GetString()!;
    }

    internal static CliResult Uix(params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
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
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            Assert.Fail($"uix {string.Join(' ', args)} did not exit within 30 s");
        }

        return new CliResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    internal sealed record CliResult(int Exit, string Out, string Err);
}
