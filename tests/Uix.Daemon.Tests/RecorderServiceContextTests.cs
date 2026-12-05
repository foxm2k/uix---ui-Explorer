using Uix.Daemon.Recorder;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary>
/// S27 review: where keys really go (foreground window, focus after named keys, Alt+Tab, pause), the start/disconnect race, the
/// value sample, Space on a button reached without a click, notification order and the release of the exclusion.
/// </summary>
public sealed partial class RecorderServiceTests
{
    private const int Alt = 0xA4;
    private const nint OtherWindow = 0x2000, InspectorWindow = 0x3000;
    private const int OtherPid = 7000, InspectorPid = 7100;

    private void OtherWindows()
    {
        _processes.Processes[OtherPid] = new Uix.Daemon.Actions.ProcessFacts(OtherPid, "other.exe", @"C:\x\other.exe", FakeActionPlatform.Medium);
        _processes.Processes[InspectorPid] = new Uix.Daemon.Actions.ProcessFacts(InspectorPid, "Uix.Inspector.exe", @"C:\x\Uix.Inspector.exe", FakeActionPlatform.Medium);
        _platform.WindowProcess = w => w == OtherWindow ? OtherPid : w == InspectorWindow ? InspectorPid : FakeRecorderPlatform.AppPid;
    }

    private string Everything(IReadOnlyList<RecordedStep> stopped)
    {
        var text = string.Join("\n", _owner.All.Select(n => System.Text.Json.JsonSerializer.Serialize(n, Protocol.UixJson.Options)))
                   + System.Text.Json.JsonSerializer.Serialize(stopped, Protocol.UixJson.Options) + Log;
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            text += CodeExportMapper.Export(new CodeExportParams { Steps = stopped, Language = language }).Code;
        }

        return text;
    }

    [Fact]
    public async Task Keys_in_another_window_are_not_translated_into_the_clicked_field()
    {
        OtherWindows();
        Field(1, value: null); // translation fallback (e.g. contenteditable)
        await StartAsync();
        _platform.Foreground = FakeRecorderPlatform.AppWindow;
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("ab");
        _platform.Foreground = OtherWindow; // Alt+Tab, a credential prompt, …
        _platform.Type("zqx");
        var stopped = await _recorder.StopAsync(_owner);
        var type = Assert.Single(stopped, s => s.Kind == RecordedStepKind.Type && !s.Redacted.GetValueOrDefault());
        Assert.Equal("ab", type.Text);
        Assert.Equal(2, _platform.Translations);
        Assert.DoesNotContain("zqx", Everything(stopped), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Keys_into_the_Inspector_are_ignored_and_end_the_field()
    {
        OtherWindows();
        Field(1, value: "");
        await StartAsync();
        _platform.Foreground = FakeRecorderPlatform.AppWindow;
        _platform.Click(40, Y(1));
        _platform.Type("ab");
        SetValue(1, "ab");
        _platform.Foreground = InspectorWindow; // the Inspector's masked "Test action" field, a step's text box
        _platform.Type("Hidden1");
        _platform.Key(RecorderKeys.Enter);
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(["Click", "Type:ab"], stopped.Select(s => s.Kind + (s.Text is { } t ? $":{t}" : "")));
        Assert.DoesNotContain("Hidden1", Everything(stopped), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task After_Enter_moves_the_focus_to_a_password_field_its_keys_are_redacted()
    {
        Field(1, value: "");
        Field(2, value: Secret, sensitive: true);
        _elements.Focused = () => FakeElementService.Located(2); // the application moves the focus on Enter
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("ada");
        SetValue(1, "ada");
        _platform.Key(RecorderKeys.Enter);
        _platform.Type(Secret);
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(["Click@e:101", "Type@e:101", "SendKeys@e:101", "Type@e:102"], stopped.Select(s => $"{s.Kind}@{s.ElementId}"));
        Assert.Equal("ada", stopped[1].Text);
        Assert.True(stopped[3].Redacted);
        Assert.Equal(RedactedReasons.Sensitive, stopped[3].RedactedReason);
        Assert.DoesNotContain("Geheim", Everything(stopped), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Alt_Tab_ends_the_field_and_the_click_context()
    {
        Field(1, value: null);
        await StartAsync();
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("ab");
        _platform.Chord(Alt, RecorderKeys.Tab);
        _platform.Type("cd");
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(2, _platform.Translations);
        Assert.Equal("ab", Assert.Single(stopped, s => s.Text is not null).Text);
        Assert.DoesNotContain("cd", Everything(stopped).Replace("code", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pause_and_resume_forget_the_clicked_field()
    {
        Field(1, value: null);
        await StartAsync();
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("ab");
        await _recorder.PauseAsync(_owner);
        await _recorder.ResumeAsync(_owner);
        _platform.Type("cd"); // typed somewhere the user clicked while paused
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(2, _platform.Translations);
        var second = stopped.Last();
        Assert.Equal(RecordedStepKind.Type, second.Kind);
        Assert.True(second.Redacted);
        Assert.Equal(RedactedReasons.Unclassified, second.RedactedReason);
    }

    [Fact]
    public async Task A_disconnect_while_the_hooks_go_in_removes_them_again()
    {
        _platform.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = _recorder.StartAsync(_owner);
        await _platform.StartWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disconnect = _recorder.OnClientDisconnectedAsync(_owner);
        _platform.StartGate.SetResult();
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        await disconnect.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(_platform.HooksInstalled);
        Assert.Null(_platform.Badge);
        Assert.False(_recorder.IsActive);
        Assert.False(_exclusion.IsRecording);
        Assert.DoesNotContain(_owner.States, s => s == RecorderState.Recording);

        _platform.StartGate = null;
        var other = new FakeRecorderClient(2);
        await _recorder.StartAsync(other);
        Assert.True(_platform.HooksInstalled);
        await _recorder.StopAsync(other);
        Assert.False(_exclusion.IsRecording);
    }

    [Fact]
    public async Task A_failed_start_releases_everything()
    {
        _platform.StartFailure = new InvalidOperationException("hook failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _recorder.StartAsync(_owner));
        Assert.False(_recorder.IsActive);
        Assert.False(_exclusion.IsRecording);
        Assert.Null(_platform.Badge);
        _platform.StartFailure = null;
        await _recorder.StartAsync(_owner);
        Assert.True(_exclusion.IsRecording);
    }

    [Fact]
    public async Task A_field_the_user_cleared_gives_no_old_text()
    {
        Field(1, value: "");
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("abc");
        SetValue(1, "abc");
        await Task.Delay(200); // a sample with "abc" is taken
        _platform.Chord(Ctrl, 'A');
        _platform.Key(RecorderKeys.Backspace);
        SetValue(1, "");
        _platform.Click(40, Y(3));
        var stopped = await _recorder.StopAsync(_owner);
        Assert.DoesNotContain(stopped, s => s.Kind == RecordedStepKind.Type);
    }

    [Fact]
    public async Task A_field_emptied_on_submit_uses_the_sample_and_is_incomplete()
    {
        Field(1, value: "");
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("ab");
        SetValue(1, "ab");
        await Task.Delay(200); // sample "ab" after two keys
        SetValue(1, "");       // the application clears the field when Enter submits …
        _platform.Type("c");   // … and the last key came before the next sample
        _platform.Key(RecorderKeys.Enter);
        var stopped = await _recorder.StopAsync(_owner);
        var type = Assert.Single(stopped, s => s.Kind == RecordedStepKind.Type);
        Assert.Equal("ab", type.Text);
        Assert.True(type.Incomplete);
    }

    [Fact]
    public async Task Space_on_a_focused_button_with_a_slow_classification_is_a_key_press()
    {
        _driver.BeforeRead = (_, ct) => Task.Delay(60, ct);
        _elements.Focused = () => FakeElementService.Located(4);
        await StartAsync();
        _platform.Key(RecorderKeys.Space); // the focus reached the button by keyboard, no click
        var stopped = await _recorder.StopAsync(_owner);
        var step = Assert.Single(stopped);
        Assert.Equal(RecordedStepKind.SendKeys, step.Kind);
        Assert.Equal("Space", step.Keys);
    }

    [Fact]
    public void The_export_marks_guarded_processes_from_the_phase_4_list()
    {
        static RecordedStep On(string process) => new()
        {
            Id = 1,
            Kind = RecordedStepKind.Click,
            Selector = "window >> button",
            Target = FakeElementService.NodeFor(1) with { Process = process },
            Warnings = [],
        };

        Assert.True(CodeExportMapper.ToCode(On("PowerShell.exe")).GuardedProcess);
        Assert.False(CodeExportMapper.ToCode(On("Uix.TestApp.Wpf.exe")).GuardedProcess);
        var code = CodeExportMapper.Export(new CodeExportParams { Steps = [On("explorer.exe")], Language = CodeLanguage.Python }).Code;
        Assert.Contains("--allow-process !explorer.exe", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_notifications_are_queued_in_the_order_the_steps_changed()
    {
        var session = new RecorderSession(_owner, null);
        session.Add(new RecordedStep { Id = 0, Kind = RecordedStepKind.Click, Text = "0", Warnings = [] }, 10, _ => { });
        var queued = new System.Collections.Concurrent.ConcurrentQueue<int>();
        Parallel.For(0, 4000, _ => session.Update(
            1,
            s => s with { Text = (int.Parse(s.Text!, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) },
            s => queued.Enqueue(int.Parse(s.Text!, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal(Enumerable.Range(1, 4000), queued);
    }

    [Fact]
    public async Task Picks_and_actions_stay_excluded_until_the_last_field_is_read()
    {
        Field(1, value: "");
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("ab");
        SetValue(1, "ab");
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Delay(200);
        _driver.BeforeValueRead = async ct =>
        {
            reading.TrySetResult();
            await release.Task.WaitAsync(ct);
        };
        var stop = _recorder.StopAsync(_owner);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(_exclusion.IsRecording); // the final read runs: no pick or executed action may start yet
        _driver.BeforeValueRead = null;
        release.SetResult();
        var stopped = await stop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(_exclusion.IsRecording);
        Assert.Equal("ab", Assert.Single(stopped, s => s.Kind == RecordedStepKind.Type).Text);
    }
}
