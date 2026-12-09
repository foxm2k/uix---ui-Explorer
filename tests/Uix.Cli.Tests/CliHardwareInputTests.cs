using Uix.Client;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-H1 (SPEC-PHASE4 §12): real <c>SendInput</c> against the own TestApps – only with <c>UIX_TEST_INPUT=1</c> (CLAUDE.md): the
/// mouse and keyboard of this session are used for a few seconds. Before every test the user must have been idle for 5 s (checked
/// with low-level hooks that see physical input only); any physical input during a test fails it with "user interfered – rerun".
/// The daemon runs on a private pipe with <c>--exit-with</c> and allows only the TestApps.
/// </summary>
[Trait("Category", "Desktop")]
[Trait("Category", "Input")]
[Collection(DesktopCollection.Name)]
public sealed class CliHardwareInputTests : IAsyncLifetime
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string WinForms = "window[process=\"Uix.TestApp.WinForms.exe\"] >> ";
    private static readonly TimeSpan RequiredIdle = TimeSpan.FromSeconds(5);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-input", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];
    private Win32UiThread? _ui;
    private UserInputWatch? _watch;
    private int _idleCount;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("UIX_TEST_INPUT") != "1")
        {
            Assert.Skip("Hardware input tests run only with UIX_TEST_INPUT=1 (they use this session's mouse and keyboard).");
        }

        Assert.False(ForegroundControl.IsDesktopLocked(), "the session is locked");
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
        _ui = await Win32UiThread.StartAsync("Uix.Test.InputWatch");
        _watch = await UserInputWatch.StartAsync(_ui);
    }

    [Fact]
    public async Task AK_H1_clicks_with_buttons_double_clicks_and_modifiers_arrive_and_leave_nothing_pressed()
    {
        var inputLog = new ActionLogFile(Path.Combine(_directory, $"wpf-input-{Guid.NewGuid():N}.log"));
        var (_, log) = LaunchWpf($"--input-log \"{inputLog.Path}\"");
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        await Click(client, new ClickParams { Selector = Wpf + "button[aid=\"InvokeButton\"]", Mode = ActionMode.Hardware });
        await log.WaitForAsync("click InvokeButton");

        // Live runs of 2026-12-09 lost one injected click each (once the double click, once Alt+middle): on failure every step names
        // its result and, read at the timeout, the action log, the TestApp's input diagnosis (queued messages with their message time,
        // window-level WPF events) and the daemon's "hardware" lines (batch and cursor-restore ticks on the same clock).
        async Task ClickAndExpectAsync(ClickParams parameters, string logPrefix)
        {
            var result = await Click(client, parameters);
            await Wait.UntilAsync(() => log.Lines().Any(l => l.StartsWith(logPrefix, StringComparison.Ordinal)), TimeSpan.FromSeconds(3), () =>
                $"""
                '{logPrefix}' after a click: mode {result.Mode}, method {result.Method}, target {result.Target.Role} '{result.Target.Name}' {result.Target.Rect}, warnings [{string.Join(", ", result.Warnings)}]
                action log: {string.Join(" | ", log.Lines())}
                daemon: {string.Join(Environment.NewLine + "  ", daemon.Log.Split(Environment.NewLine).Where(l => l.Contains("hardware", StringComparison.Ordinal)))}
                input log:
                  {string.Join(Environment.NewLine + "  ", inputLog.Lines())}
                """);
        }

        await ClickAndExpectAsync(new ClickParams { Selector = Wpf + "*[aid=\"MouseTarget\"]", Mode = ActionMode.Hardware, Offset = new Point(10, 10) }, "mouse Left x1 at");
        await ClickAndExpectAsync(new ClickParams { Selector = Wpf + "*[aid=\"MouseTarget\"]", ClickCount = 2 }, "mouse Left x2 at");
        await ClickAndExpectAsync(new ClickParams { Selector = Wpf + "*[aid=\"MouseTarget\"]", Button = MouseButton.Right, Modifiers = ["Ctrl", "Shift"] }, "mouse Right x1 Control+Shift");
        await ClickAndExpectAsync(new ClickParams { Selector = Wpf + "*[aid=\"MouseTarget\"]", Button = MouseButton.Middle, Modifiers = ["Alt"] }, "mouse Middle x1 Alt");

        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    [Fact]
    public async Task AK_H1_unicode_text_and_chords_arrive_through_the_keyboard()
    {
        var (app, log) = LaunchWpf();
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        // D1: the window is usually in the background → activation (SetForegroundWindow or a click into the field).
        const string text = "äöü ß € 😀 Zeile";
        var typed = await Act(client.InvokeAsync<ActionResult>(
            UixMethods.ActionType, new TypeParams { Selector = Wpf + "edit[aid=\"TextInput\"]", Text = text, Mode = ActionMode.Hardware }, Ct));
        Assert.True(typed.Executed);
        Assert.Equal(ActionMode.Hardware, typed.Mode);
        Assert.True(typed.Verified, string.Join(", ", typed.Warnings));
        Assert.Equal(text, app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);

        // Appending keeps the content (Ctrl+End).
        var appended = await Act(client.InvokeAsync<ActionResult>(
            UixMethods.ActionType, new TypeParams { Selector = Wpf + "edit[aid=\"TextInput\"]", Text = " 2", Replace = false, Mode = ActionMode.Hardware }, Ct));
        Assert.True(appended.Verified);
        Assert.Equal(text + " 2", app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);

        var keys = await Act(client.InvokeAsync<ActionResult>(
            UixMethods.ActionSendKeys, new SendKeysParams { Selector = Wpf + "edit[aid=\"KeyTarget\"]", Keys = "Ctrl+Shift+Left F5 Alt+X Ctrl+A Shift+Home*2" }, Ct));
        Assert.Equal(ActionMode.Hardware, keys.Mode);
        foreach (var line in new[] { "key Ctrl+Shift+Left", "key F5", "key Alt+X", "key Ctrl+A", "key Shift+Home" })
        {
            await log.WaitForAsync(line, TimeSpan.FromSeconds(3));
        }

        Assert.Equal(2, log.Lines().Count(l => l == "key Shift+Home"));

        // Sensitive targets: with --allow-sensitive-input only (this daemon has it not) – the text never shows up anywhere.
        var secret = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":"window[process=\"Uix.TestApp.Wpf.exe\"] >> edit[aid=\"PasswordInput\"]","text":"S3cr3t-Hw","mode":"hardware"}""");
        Assert.Equal("sensitiveTarget", ActionDaemon.Reason(secret));
        Assert.DoesNotContain("S3cr3t-Hw", daemon.Audit() + daemon.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(text, daemon.Audit() + daemon.Log, StringComparison.Ordinal);

        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    [Fact]
    public async Task AK_H1_sensitive_input_with_permission_types_into_the_password_box_without_reading_it_back()
    {
        var (_, log) = LaunchWpf();
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory, "--allow-sensitive-input"));
        await using var client = await daemon.ConnectAsync();
        await WaitForIdleAsync();
        var start = _watch!.Count;

        var result = await Act(client.InvokeAsync<ActionResult>(
            UixMethods.ActionType, new TypeParams { Selector = Wpf + "edit[aid=\"PasswordInput\"]", Text = "Gehe1m!", Mode = ActionMode.Hardware }, Ct));
        Assert.Null(result.Verified);
        await log.WaitForAsync("password length 7", TimeSpan.FromSeconds(3));
        Assert.DoesNotContain("Gehe1m!", daemon.Audit() + daemon.Log, StringComparison.Ordinal);
        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
    }

    [Fact]
    public async Task AK_H1_auto_uses_hardware_for_a_winforms_tool_strip_button()
    {
        var (_, log) = LaunchWinForms();
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        var result = await Click(client, new ClickParams { Selector = WinForms + "button[name=\"Werkzeug\"]" });
        Assert.Equal(ActionMode.Hardware, result.Mode);
        await log.WaitForAsync("click ToolButton");
        AssertUndisturbed(start);
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    /// <summary>AK-O4 (SPEC-PHASE5 §9): a word on the GDI canvas found only by OCR is clicked by hardware and the click hits it.</summary>
    [Fact]
    public async Task AK_O4_an_ocr_word_is_clicked_by_hardware()
    {
        var clicks = Path.Combine(_directory, $"ocr-{Guid.NewGuid():N}.log");
        var app = Own(await OcrTestApp.LaunchAsync(clickLog: clicks));
        var daemon = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await Wait.UntilAsync(() => CliDesktopTests.Uix("status", "--pipe", daemon.Pipe).Out.Contains("ocr: ", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        if (!CliDesktopTests.Uix("status", "--pipe", daemon.Pipe).Out.Contains("ocr: ready", StringComparison.Ordinal))
        {
            Assert.Skip("The OCR driver is not ready (no OCR language installed?).");
        }

        Assert.Single(await app.RectsAsync(), r => r.Text == "Speichern");
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        var result = await Click(client, new ClickParams { Selector = OcrTestApp.Canvas + " >> ocr::word[name~=\"Speichern\"]" });
        Assert.Equal((ActionMode.Hardware, "sendInput.click"), (result.Mode, result.Method));
        var log = new ActionLogFile(clicks);
        await Wait.UntilAsync(() => log.Lines().Any(l => l.StartsWith("click Speichern ", StringComparison.Ordinal)), TimeSpan.FromSeconds(3),
            "click log: " + string.Join(" | ", log.Lines()));
        // The TestApp names the word whose ink rectangle contains the click (client pixels): "click Speichern" is the hit, and it was
        // the only click.
        Assert.Equal("click Speichern", string.Join(' ', Assert.Single(log.Lines()).Split(' ').Take(2)));

        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    public async ValueTask DisposeAsync()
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

        if (_watch is not null)
        {
            await _watch.DisposeAsync();
        }

        _ui?.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    private async Task<ActionResult> Click(UixClient client, ClickParams parameters)
    {
        var result = await Act(client.InvokeAsync<ActionResult>(UixMethods.ActionClick, parameters, Ct));
        Assert.True(result.Executed);
        return result;
    }

    /// <summary>Waits (≤ 30 s) until no physical input arrived for 5 s; otherwise the test is skipped, nothing was sent.</summary>
    private async Task WaitForIdleAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (_watch!.IdleTime < RequiredIdle)
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Skip("The user was not idle for 5 s (mouse/keyboard in use) – nothing was sent; rerun with hands off.");
            }

            await Task.Delay(200, Ct);
        }

        _idleCount = _watch.Count;
    }

    /// <summary>
    /// One action call. If it fails while physical input arrived since the idle check, the user moved the mouse or typed: the daemon
    /// aborted on purpose (<c>userInput</c>), so the test reports that instead of the action error.
    /// </summary>
    private async Task<T> Act<T>(Task<T> call)
    {
        try
        {
            return await call;
        }
        catch (UixRpcException) when (_watch!.Count != _idleCount)
        {
            Assert.Fail("user interfered – rerun (physical mouse or keyboard input during the test; the daemon stopped on purpose)");
            throw;
        }
    }

    private void AssertUndisturbed(int start) =>
        Assert.True(_watch!.Count == start, "user interfered – rerun (physical mouse or keyboard input during the test)");

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    private (TestAppSession App, ActionLogFile Log) LaunchWpf(string extra = "")
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"wpf-{Guid.NewGuid():N}.log"));
        return (Own(TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log.Path}\" {extra}")), log);
    }

    private (TestAppSession App, ActionLogFile Log) LaunchWinForms()
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"winforms-{Guid.NewGuid():N}.log"));
        return (Own(TestAppSession.Launch(TestAppKind.WinForms, $"--actions --position 1400,140 --action-log \"{log.Path}\"")), log);
    }
}
