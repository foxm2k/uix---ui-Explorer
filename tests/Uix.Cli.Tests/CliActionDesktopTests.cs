using System.Diagnostics;
using Uix.Client;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S20 against the real TestApps and a real <c>uix.exe daemon --allow-actions</c> (private pipe, <c>--exit-with</c>):
/// AK-U1 (semantic UIA actions in the background: cursor and foreground stay), D2 (WinForms modal dialog: <c>dispatched</c>,
/// the process stays reachable) and AK-W1 (real auto-waiting). No hardware input: whatever would need <c>SendInput</c> runs as
/// <c>dryRun</c> only. Every reaction of the apps is checked through their action log.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliActionDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string WinForms = "window[process=\"Uix.TestApp.WinForms.exe\"] >> ";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-act", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public CliActionDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AK_U1_semantic_actions_change_neither_cursor_nor_foreground_wpf()
    {
        var (app, log) = LaunchWpf();
        var target = app.ProcessId;
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await using var guard = await DesktopGuard.StartAsync();

        var click = await Act(guard, target, client, UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"InvokeButton\"]" });
        Assert.True(click.Executed);
        Assert.Equal(ActionMode.Semantic, click.Mode);
        Assert.Equal("uia.invoke", click.Method);
        await log.WaitForAsync("click InvokeButton");

        Assert.Equal("uia.toggle", (await Act(guard, target, client, UixMethods.ActionClick, new ClickParams { Selector = Wpf + "checkbox[aid=\"ToggleCheck\"]" })).Method);
        await log.WaitForAsync("toggle ToggleCheck=True");
        Assert.Equal("uia.expandCollapse", (await Act(guard, target, client, UixMethods.ActionClick, new ClickParams { Selector = Wpf + "*[aid=\"DetailsExpander\"]" })).Method);
        await log.WaitForAsync("expand DetailsExpander=True");
        await Act(guard, target, client, UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"InvokeButton\"]" });
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "click InvokeButton") == 2);

        var type = await Act(guard, target, client, UixMethods.ActionType, new TypeParams { Selector = Wpf + "edit[aid=\"TextInput\"]", Text = "Grüße äöü ß € 😀" });
        Assert.Equal("uia.setValue", type.Method);
        Assert.True(type.Verified);
        Assert.Equal("Grüße äöü ß € 😀", app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);
        var append = await Act(guard, target, client, UixMethods.ActionType, new TypeParams { Selector = Wpf + "edit[aid=\"TextInput\"]", Text = "!", Replace = false });
        Assert.True(append.Verified);
        Assert.Equal("Grüße äöü ß € 😀!", app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);

        var select = await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = Wpf + "combobox[aid=\"ModeCombo\"]", ItemText = "Experte" });
        Assert.True(select.Verified);
        await log.WaitForAsync("select ModeCombo=Experte");
        await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = Wpf + "list[aid=\"ChoiceList\"]", ItemNth = 2 });
        await log.WaitForAsync("select ChoiceList=Beta");
        await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = Wpf + "list[aid=\"ChoiceList\"]", ItemText = "Delta", Additive = true });
        await log.WaitForAsync("select ChoiceList=Beta,Delta");

        // Virtualised: the item does not exist in the UIA tree before ItemContainer/Realize.
        var virtualItem = await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = Wpf + "list[aid=\"VirtualList\"]", ItemText = "Eintrag 0750" });
        Assert.True(virtualItem.Verified);
        await log.WaitForAsync("select VirtualList=Eintrag 0750");

        var missing = await daemon.RawAsync(UixMethods.ActionSelect, $$"""{"selector":{{Json(Wpf + "list[aid=\"ChoiceList\"]")}},"itemText":"Omega","timeoutMs":0}""");
        Assert.Equal("notFound", ActionDaemon.Reason(missing));

        var focus = await Act(guard, target, client, UixMethods.ActionFocus, new FocusParams { Selector = Wpf + "edit[aid=\"KeyTarget\"]" });
        Assert.True(focus.Verified);

        // The password box is sensitive: semantic type is refused without --allow-sensitive-input, text never appears.
        var secret = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Wpf + "edit[aid=\"PasswordInput\"]")}},"text":"S3cr3t-Wpf"}""");
        Assert.Equal("sensitiveTarget", ActionDaemon.Reason(secret));
        Assert.DoesNotContain("S3cr3t-Wpf", secret.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("password", StringComparison.Ordinal));

        var audit = daemon.Audit();
        Assert.Contains("\"outcome\":\"executed\"", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("Grüße", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("S3cr3t-Wpf", audit + daemon.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_U1_semantic_actions_change_neither_cursor_nor_foreground_winforms()
    {
        var (app, log) = LaunchWinForms();
        var target = app.ProcessId;
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await using var guard = await DesktopGuard.StartAsync();

        // D2: WinForms controls with an own HWND use the MSAA default action in auto (never blocks behind a dialog).
        var ok = await Act(guard, target, client, UixMethods.ActionClick, new ClickParams { Selector = WinForms + "button[aid=\"OkButton\"]" });
        Assert.Equal("uia.msaaDefaultAction", ok.Method);
        await log.WaitForAsync("click OkButton");
        await Act(guard, target, client, UixMethods.ActionClick, new ClickParams { Selector = WinForms + "checkbox[aid=\"ToggleCheck\"]" });
        await log.WaitForAsync("toggle ToggleCheck=True");

        var type = await Act(guard, target, client, UixMethods.ActionType, new TypeParams { Selector = WinForms + "edit[aid=\"NameTextBox\"]", Text = "Zeile äöü" });
        Assert.True(type.Verified);
        Assert.Equal("Zeile äöü", app.ElementOf("NameTextBox").Patterns.Value.Pattern.Value.Value);

        Assert.True((await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = WinForms + "combobox[aid=\"ModeComboBox\"]", ItemText = "Experte" })).Verified);
        await log.WaitForAsync("select ModeComboBox=Experte");
        await Act(guard, target, client, UixMethods.ActionSelect, new SelectParams { Selector = WinForms + "list[aid=\"ItemsListBox\"]", ItemText = "Gamma" });
        await log.WaitForAsync("select ItemsListBox=Gamma");

        // A tool strip button has no own window: auto plans hardware (dry run only, against a daemon that may use hardware).
        var hardwareDaemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var hardwareClient = await hardwareDaemon.ConnectAsync();
        var tool = await hardwareClient.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = WinForms + "button[name=\"Werkzeug\"]", DryRun = true }, Ct);
        Assert.Equal(ActionMode.Hardware, tool.Mode);
        Assert.False(tool.Executed);
        Assert.DoesNotContain("click ToolButton", log.Lines());
    }

    [Fact]
    public async Task D2_a_modal_dialog_reports_dispatched_and_the_app_stays_reachable()
    {
        var (_, log) = LaunchWinForms("--dialog-autoclose-ms 4000");
        var (_, wpfLog) = LaunchWpf();
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        // auto: MSAA default action; the call returns late (modal loop), so it is "dispatched" with TargetBusy – not an error.
        var auto = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = WinForms + "button[aid=\"DialogButton\"]" }, Ct);
        Assert.Equal("uia.msaaDefaultAction", auto.Method);
        Assert.True(auto.Executed);
        await log.WaitForAsync("dialog open");
        if (auto.Dispatched == true)
        {
            Assert.Contains("TargetBusy", auto.Warnings);
        }

        // The process stays readable and actionable: the dialog itself is found and closed by an action.
        var close = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionInvoke, new InvokeParams { Selector = "window[name=\"Uix Dialog\"] >> button[aid=\"DialogOkButton\"]" }, Ct);
        Assert.True(close.Executed);
        await log.WaitForAsync("dialog closed");

        // Explicit semantic: UIA Invoke blocks (probe P2) → dispatched + TargetBusy after ~1 s, no retry, no fallback.
        var watch = Stopwatch.StartNew();
        var semantic = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionInvoke, new InvokeParams { Selector = WinForms + "button[aid=\"DialogButton\"]", Mode = ActionMode.Semantic }, Ct);
        Assert.Equal("uia.invoke", semantic.Method);
        Assert.True(semantic.Dispatched);
        Assert.Contains("TargetBusy", semantic.Warnings);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(4));
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "dialog open") == 2);

        // Other applications stay reachable meanwhile (the blocked call sits on its own action thread, not on a lane).
        var wpf = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"InvokeButton\"]", TimeoutMs = 8000 }, Ct);
        Assert.True(wpf.Executed);
        await wpfLog.WaitForAsync("click InvokeButton");

        // After the dialog closed itself, the WinForms app answers UIA again.
        await log.WaitForAsync("dialog closed", TimeSpan.FromSeconds(10));
        Assert.Equal(2, log.Lines().Count(l => l == "dialog closed"));
        var after = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = WinForms + "button[aid=\"OkButton\"]", TimeoutMs = 8000 }, Ct);
        Assert.True(after.Executed);
        await log.WaitForAsync("click OkButton");
        Assert.Contains("\"outcome\":\"dispatched\"", daemon.Audit(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_W1_a_delayed_enabled_button_is_clicked_only_after_it_is_enabled()
    {
        var (_, log) = LaunchWpf("--delay-ms 1200");
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmEnable\"]" }, Ct);
        await log.WaitForAsync("armed enable");
        var result = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"DelayedEnableButton\"]" }, Ct);
        Assert.True(result.Executed);
        Assert.InRange(result.WaitedMs, 500, 5000);
        await log.WaitForAsync("click DelayedEnableButton");
        var lines = log.Lines();
        Assert.True(lines.ToList().IndexOf("armed enable") < lines.ToList().IndexOf("click DelayedEnableButton"));

        // timeoutMs 0 checks exactly once: armed again, the disabled button fails at once.
        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmEnable\"]" }, Ct);
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "armed enable") == 2);
        var watch = Stopwatch.StartNew();
        var once = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Wpf + "button[aid=\"DelayedEnableButton\"]")}},"timeoutMs":0}""");
        Assert.Equal(UixErrorCodes.NotActionable, ActionDaemon.Code(once));
        Assert.Equal("notEnabled", ActionDaemon.Reason(once));
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(900), $"timeoutMs 0 took {watch.ElapsedMilliseconds} ms");
        Assert.Single(log.Lines(), l => l == "click DelayedEnableButton");
    }

    [Fact]
    public async Task AK_W1_an_appearing_element_is_awaited()
    {
        var (_, log) = LaunchWpf("--delay-ms 1000");
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmShow\"]" }, Ct);
        var result = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"AppearingButton\"]" }, Ct);
        Assert.True(result.Executed);
        Assert.InRange(result.WaitedMs, 400, 5000);
        await log.WaitForAsync("click AppearingButton");
    }

    [Fact]
    public async Task AK_W1_a_moving_element_waits_for_stability_and_a_covered_one_is_occluded()
    {
        var (_, log) = LaunchWpf("--delay-ms 1200");
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory)); // hardware dry runs only, nothing is sent
        await using var client = await daemon.ConnectAsync();

        // Stability and the hit test only matter for pointer input: checked with a hardware dry run (nothing is sent).
        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmMove\"]", Mode = ActionMode.Semantic }, Ct);
        var moving = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"MovingButton\"]", Mode = ActionMode.Hardware, DryRun = true }, Ct);
        Assert.InRange(moving.WaitedMs, 700, 6000);
        Assert.Contains(moving.Checks, c => c is { Name: "stable", Passed: true });
        Assert.Null(moving.Policy);

        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmCover\"]", Mode = ActionMode.Semantic }, Ct);
        await log.WaitForAsync("armed cover");
        var covered = await daemon.RawAsync(
            UixMethods.ActionClick, $$"""{"selector":{{Json(Wpf + "button[aid=\"CoveredButton\"]")}},"mode":"hardware","dryRun":true,"timeoutMs":300}""");
        Assert.Equal("occluded", ActionDaemon.Reason(covered));

        // Once the cover is gone the same dry run passes.
        var free = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"CoveredButton\"]", Mode = ActionMode.Hardware, DryRun = true, TimeoutMs = 5000 }, Ct);
        Assert.Contains(free.Checks, c => c is { Name: "receivesEvents", Passed: true });
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("click Moving", StringComparison.Ordinal) || l.StartsWith("click Covered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AK_W1_two_matches_are_ambiguous_and_nothing_runs()
    {
        var (_, log) = LaunchWpf();
        var daemon = Own(await ActionDaemon.StartAsync(_directory));

        var watch = Stopwatch.StartNew();
        var response = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Wpf + "button[name=\"Doppelt\"]")}}}""");
        Assert.Equal("ambiguous", ActionDaemon.Reason(response));
        Assert.Equal(2, response.GetProperty("error").GetProperty("data").GetProperty("count").GetInt32());
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(4));
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("click Duplicate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AK_W1_cancel_returns_quickly_and_nothing_runs()
    {
        var (_, log) = LaunchWpf("--delay-ms 2500");
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Wpf + "button[aid=\"ArmEnable\"]" }, Ct);
        await log.WaitForAsync("armed enable");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Wpf + "button[aid=\"DelayedEnableButton\"]" }, cts.Token);
        await Task.Delay(400, Ct);
        Assert.False(pending.IsCompleted);
        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"cancel took {watch.ElapsedMilliseconds} ms");

        // Nothing is executed later either: the button becomes enabled, but the cancelled action is gone.
        await Task.Delay(3000, Ct);
        Assert.DoesNotContain("click DelayedEnableButton", log.Lines());
        await Wait.UntilAsync(() => daemon.Audit().Contains("\"outcome\":\"cancelled\"", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        // Daemon first (reverse order), then the apps; one failure must not leave the others running.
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    private (TestAppSession App, ActionLogFile Log) LaunchWpf(string? extra = null)
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"wpf-{Guid.NewGuid():N}.log"));
        var app = Own(TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log.Path}\" {extra}".TrimEnd()));
        return (app, log);
    }

    private (TestAppSession App, ActionLogFile Log) LaunchWinForms(string? extra = null)
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"winforms-{Guid.NewGuid():N}.log"));
        var app = Own(TestAppSession.Launch(TestAppKind.WinForms, $"--actions --position 1400,140 --action-log \"{log.Path}\" {extra}".TrimEnd()));
        return (app, log);
    }

    /// <summary>
    /// One action; afterwards the cursor must be unchanged and no <b>other</b> application may have come to the front (AK-U1).
    /// A UIA pattern call lets Windows activate the target's own window (S20 finding, also with a plain System.Windows.Automation
    /// client; the MSAA default action does not) – allowed for <paramref name="target"/> only. Skipped if the user moved the mouse
    /// or typed meanwhile (then the comparison says nothing).
    /// </summary>
    private static async Task<ActionResult> Act(DesktopGuard guard, int target, UixClient client, string method, object parameters)
    {
        var before = guard.Snapshot();
        var result = await client.InvokeAsync<ActionResult>(method, parameters, Ct);
        Assert.True(result.Executed, $"{method} not executed");
        Assert.Equal(ActionMode.Semantic, result.Mode);
        guard.AssertUnchanged(before, method, target);
        return result;
    }

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    /// <summary>Cursor and foreground, plus a hook-based watch for physical input that would invalidate the comparison.</summary>
    private sealed class DesktopGuard : IAsyncDisposable
    {
        private readonly Win32UiThread _ui;
        private readonly UserInputWatch _watch;

        private DesktopGuard(Win32UiThread ui, UserInputWatch watch)
        {
            _ui = ui;
            _watch = watch;
        }

        public static async Task<DesktopGuard> StartAsync()
        {
            var ui = await Win32UiThread.StartAsync("Uix.Test.Guard");
            return new DesktopGuard(ui, await UserInputWatch.StartAsync(ui));
        }

        public (ScreenPoint Cursor, nint Foreground, int Inputs) Snapshot() =>
            (ForegroundControl.CursorPosition(), ForegroundControl.ForegroundWindow(), _watch.Count);

        public void AssertUnchanged((ScreenPoint Cursor, nint Foreground, int Inputs) before, string method, int target)
        {
            var after = Snapshot();
            if (after.Inputs != before.Inputs)
            {
                TestContext.Current.SendDiagnosticMessage($"{method}: physical input during the action, cursor/foreground not compared");
                return;
            }

            Assert.True(before.Cursor == after.Cursor, $"{method} moved the cursor from {before.Cursor} to {after.Cursor}");
            if (before.Foreground != after.Foreground)
            {
                var now = ForegroundControl.ForegroundProcessId();
                Assert.True(now == target, $"{method} brought another application to the front (pid {now})");
                TestContext.Current.SendDiagnosticMessage($"{method}: Windows activated the target's own window after the UIA call");
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _watch.DisposeAsync();
            _ui.Dispose();
        }
    }
}
