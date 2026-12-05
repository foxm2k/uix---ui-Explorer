using Uix.Daemon.Highlight;
using Uix.Daemon.Picker;
using Uix.Daemon.Recorder;
using Uix.Daemon.Selectors;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// The recorder against fake hooks (SPEC-PHASE5 §6, AK-R1/AK-R2/AK-R3 logic): bundling of clicks, field texts and keys, target
/// resolution, classification and redaction, pause/resume and the owner's disconnect. Buttons of the fake tree are 100 px high
/// (<c>e:100+i</c> at y = i·100); fields are buttons the fake action driver marks editable.
/// </summary>
public sealed partial class RecorderServiceTests : IAsyncDisposable
{
    private const int Shift = 0xA0, Ctrl = 0xA2;
    private const string Secret = "Geheim42";

    private readonly FakeRecorderPlatform _platform = new();
    private readonly FakeElementService _elements = new();
    private readonly FakeActionDriver _driver = new();
    private readonly FakeActionPlatform _processes = new();
    private readonly InputExclusion _exclusion = new();
    private readonly StringWriter _logText = new();
    private readonly TextWriterLog _log;
    private readonly FakeRecorderClient _owner = new(1);
    private RecorderService _recorder;

    public RecorderServiceTests()
    {
        _log = new TextWriterLog(_logText);
        _recorder = Create(withSelectors: true);
    }

    private RecorderService Create(bool withSelectors) => new(
        _platform, _elements, new RecorderTargets(_elements, _processes, [_driver], daemonProcessId: 1), _exclusion, _log,
        withSelectors ? new SelectorService(_elements, new HighlightService(NullHighlightPlatform.Instance, _log)) : null)
    {
        SampleDelay = TimeSpan.FromMilliseconds(30),
        FocusSettle = TimeSpan.FromMilliseconds(20),
    };

    private static int Y(int button) => (button * 100) + 50;

    private FakeNode Node(int button) => (FakeNode)_elements.ResolveNodeAsync($"e:{100 + button}", CancellationToken.None).GetAwaiter().GetResult();

    private void Field(int button, string? value = "", bool sensitive = false) =>
        _driver.Configure(Node(button), s =>
        {
            s.Editable = true;
            s.Value = value;
            s.Sensitive = sensitive;
        });

    private void SetValue(int button, string value) => _driver.Configure(Node(button), s => s.Value = value);

    private string Log
    {
        get
        {
            lock (_logText)
            {
                return _logText.ToString();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _recorder.DisposeAsync();
        _log.Dispose();
    }

    private Task StartAsync() => _recorder.StartAsync(_owner);

    [Fact]
    public async Task Start_installs_hooks_shows_the_badge_and_reports_recording()
    {
        await StartAsync();
        Assert.True(_platform.HooksInstalled);
        Assert.False(_platform.Badge);
        Assert.True(_exclusion.IsRecording);
        await WaitAsync(() => _owner.States.Contains(RecorderState.Recording));
    }

    [Fact]
    public async Task A_click_becomes_a_step_and_its_selector_follows()
    {
        await StartAsync();
        _platform.Click(40, Y(1));
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 1 && s[0].Selector is not null);
        var step = steps[0];
        Assert.Equal(RecordedStepKind.Click, step.Kind);
        Assert.Equal("e:101", step.ElementId);
        Assert.Contains("el1", step.Selector, StringComparison.Ordinal);
        Assert.True(step.Unique);
        Assert.Empty(step.Warnings);
        // First the step without selector, then the update (SPEC-PHASE5 §6.5).
        Assert.IsType<RecorderStepNotification>(_owner.All.First(n => n is RecorderStepNotification or RecorderStepUpdatedNotification));
        Assert.Null(((RecorderStepNotification)_owner.All.First(n => n is RecorderStepNotification)).Step.Selector);
    }

    [Fact]
    public async Task Two_quick_clicks_on_the_same_element_are_a_double_click()
    {
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Click(41, Y(1), afterMs: 60);
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 1 && s[0].Kind == RecordedStepKind.DoubleClick);
        Assert.Single(steps);

        // Too slow for the double-click time: two clicks.
        _platform.Click(40, Y(2), afterMs: 50);
        _platform.Click(40, Y(2), afterMs: 900);
        await _owner.WaitForStepsAsync(s => s.Count == 3 && s.Skip(1).All(x => x.Kind == RecordedStepKind.Click));
    }

    [Fact]
    public async Task Right_click_middle_click_drag_and_modifiers()
    {
        await StartAsync();
        _platform.Click(40, Y(0), RecorderMouseButton.Right);
        _platform.Click(40, Y(1), RecorderMouseButton.Middle);
        _platform.Down(40, Y(2));
        _platform.Up(70, Y(2));
        _platform.KeyDown(Ctrl);
        _platform.Click(40, Y(3));
        _platform.KeyUp(Ctrl);
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 2 && s[0].Warnings.Contains(RecorderService.WarningDrag) && s[1].Selector is not null);
        Assert.Equal(RecordedStepKind.RightClick, steps[0].Kind);
        Assert.Equal("e:100", steps[0].ElementId);
        Assert.Equal(RecordedStepKind.Click, steps[1].Kind);
        Assert.Equal(["ctrl"], steps[1].Modifiers);
    }

    [Theory]
    [InlineData("Uix.Inspector.exe")]
    [InlineData("uix.exe")]
    [InlineData("LogonUI.exe")]
    [InlineData("consent.exe")]
    public async Task Clicks_on_blocked_processes_are_ignored(string process)
    {
        const int Blocked = 5150;
        _processes.Processes[Blocked] = new Uix.Daemon.Actions.ProcessFacts(Blocked, process, $@"C:\x\{process}", FakeActionPlatform.Medium);
        _platform.RootProcess = (_, y) => y < 100 ? Blocked : FakeActionPlatform.AppPid;
        await StartAsync();
        _platform.Click(40, Y(0));
        _platform.Click(40, Y(1));
        var steps = await _owner.WaitForStepsAsync(s => s.Count >= 1);
        await Task.Delay(100);
        Assert.Equal(["e:101"], _owner.Steps.Select(s => s.ElementId));
        Assert.Single(steps);
    }

    [Fact]
    public async Task Clicks_on_the_Inspectors_WebView2_are_ignored()
    {
        const int Inspector = 6000, WebView = 6001;
        _processes.Processes[Inspector] = new Uix.Daemon.Actions.ProcessFacts(Inspector, "Uix.Inspector.exe", @"C:\x\Uix.Inspector.exe", FakeActionPlatform.Medium);
        _processes.Processes[WebView] = new Uix.Daemon.Actions.ProcessFacts(WebView, "msedgewebview2.exe", @"C:\x\msedgewebview2.exe", FakeActionPlatform.Medium, ParentProcessId: Inspector);
        _platform.RootProcess = (_, _) => WebView;
        await StartAsync();
        _platform.Click(40, Y(1));
        await Task.Delay(200);
        Assert.Empty(_owner.Steps);
    }

    [Fact]
    public async Task Text_comes_from_the_fields_value_and_keys_are_never_translated()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("Hallo Welt");
        SetValue(1, "Hallo Welt (autocorrected)");
        _platform.Click(40, Y(2));
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 3 && s.All(x => x.Selector is not null));
        Assert.Equal([RecordedStepKind.Click, RecordedStepKind.Type, RecordedStepKind.Click], steps.Select(s => s.Kind));
        Assert.Equal("Hallo Welt (autocorrected)", steps[1].Text);
        Assert.Null(steps[1].Replace);
        Assert.Null(steps[1].Redacted);
        Assert.Equal("e:101", steps[1].ElementId);
        Assert.Equal(0, _platform.Translations);
    }

    [Fact]
    public async Task A_password_field_gives_a_redacted_step_and_its_text_appears_nowhere()
    {
        Field(1, value: Secret, sensitive: true);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type(Secret);
        _platform.Key(RecorderKeys.Enter);
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 3 && s.All(x => x.Selector is not null));
        var type = Assert.Single(steps, s => s.Kind == RecordedStepKind.Type);
        Assert.True(type.Redacted);
        Assert.Equal(RedactedReasons.Sensitive, type.RedactedReason);
        Assert.Null(type.Text);
        Assert.Equal("Enter", steps[2].Keys);
        Assert.Equal(0, _platform.Translations);
        Assert.Equal(0, _driver.ValueReads);
        var stopped = await _recorder.StopAsync(_owner);

        // AK-R2: neither the notifications, the result, the log nor the export contain the text.
        var everything = string.Join("\n", _owner.All.Select(n => System.Text.Json.JsonSerializer.Serialize(n, Protocol.UixJson.Options)))
                         + System.Text.Json.JsonSerializer.Serialize(stopped, Protocol.UixJson.Options) + Log;
        foreach (var language in Enum.GetValues<CodeLanguage>())
        {
            everything += CodeExportMapper.Export(new CodeExportParams { Steps = stopped, Language = language }).Code;
        }

        Assert.DoesNotContain(Secret, everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Geheim", everything, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UIX_SECRET_1", everything, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("explorer.exe", FakeActionPlatform.Medium, RedactedReasons.ProtectedProcess)]
    [InlineData("cmd.exe", FakeActionPlatform.Medium, RedactedReasons.ProtectedProcess)]
    [InlineData("fake.exe", FakeActionPlatform.High, RedactedReasons.AccessDenied)]
    public async Task Guarded_or_elevated_targets_get_no_text(string process, int integrity, string reason)
    {
        _processes.SetApp(process, integrity);
        Field(1, value: "visible?");
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("abc");
        await _recorder.StopAsync(_owner);
        var type = Assert.Single(_owner.Steps, s => s.Kind == RecordedStepKind.Type);
        Assert.True(type.Redacted);
        Assert.Equal(reason, type.RedactedReason);
        Assert.Null(type.Text);
        Assert.Equal(0, _driver.ValueReads);
    }

    [Fact]
    public async Task Typing_without_a_field_is_redacted_as_unclassified()
    {
        await StartAsync();
        _platform.Type("abc"); // nothing clicked, no focus known
        await _recorder.StopAsync(_owner);
        var type = Assert.Single(_owner.Steps);
        Assert.Equal(RecordedStepKind.Type, type.Kind);
        Assert.True(type.Redacted);
        Assert.Equal(RedactedReasons.Unclassified, type.RedactedReason);
        Assert.Contains(RecorderService.WarningNoTarget, type.Warnings);
        Assert.Equal(0, _platform.Translations);
    }

    [Fact]
    public async Task Typing_into_the_focused_field_without_a_click_uses_the_focus()
    {
        Field(2, value: "");
        _elements.Focused = () => FakeElementService.Located(2);
        await StartAsync();
        _platform.Type("xy");
        SetValue(2, "xy");
        var stopped = await _recorder.StopAsync(_owner);
        var type = Assert.Single(stopped);
        Assert.Equal("xy", type.Text);
        Assert.Equal("e:102", type.ElementId);
        Assert.NotNull(type.Selector);
    }

    [Fact]
    public async Task Fields_without_a_value_are_translated_only_after_classification()
    {
        Field(1, value: null); // e.g. contenteditable: no readable value
        await StartAsync();
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("Ab1");
        _platform.KeyDown(0xDC); // dead '^' …
        _platform.Key('E');      // … plus 'e' = 'ê'
        _platform.Key(RecorderKeys.Backspace);
        _platform.Key('Z');
        var stopped = await _recorder.StopAsync(_owner);
        var type = Assert.Single(stopped, s => s.Kind == RecordedStepKind.Type);
        Assert.Equal("Ab1z", type.Text);
        Assert.False(type.Replace);
        Assert.Null(type.Incomplete);
    }

    [Fact]
    public async Task Named_keys_become_sendKeys_steps_and_repeats_are_merged()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("ab");
        SetValue(1, "ab");
        _platform.Key(RecorderKeys.Enter);
        _platform.Key(RecorderKeys.Down);
        _platform.Key(RecorderKeys.Down);
        _platform.Key(RecorderKeys.Down);
        _platform.Chord(Ctrl, 'S');
        _platform.KeyDown(0x5B); // Windows key chords are never recorded
        _platform.Key('R');
        _platform.KeyUp(0x5B);
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(
            ["Click", "Type:ab", "SendKeys:Enter", "SendKeys:Down*3", "SendKeys:Ctrl+S"],
            stopped.Select(s => s.Kind + (s.Text is { } t ? ":" + t : s.Keys is { } k ? ":" + k : "")));
        Assert.All(stopped.Skip(2), s => Assert.Equal("e:101", s.ElementId));
    }

    [Fact]
    public async Task Editing_keys_and_clipboard_chords_inside_a_field_are_part_of_its_value()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("abc");
        _platform.Key(RecorderKeys.Backspace);
        _platform.Key(RecorderKeys.Left);
        _platform.Chord(Ctrl, 'V');
        SetValue(1, "aXb");
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(["Click", "Type"], stopped.Select(s => s.Kind.ToString()));
        Assert.Equal("aXb", stopped[1].Text);
    }

    [Fact]
    public async Task Tab_that_moves_the_focus_is_navigation_not_a_step()
    {
        Field(1);
        Field(2);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("a");
        SetValue(1, "a");
        _elements.Focused = () => FakeElementService.Located(2);
        _platform.Key(RecorderKeys.Tab);
        _platform.Type("b");
        SetValue(2, "b");
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(["Click", "Type:a@e:101", "Type:b@e:102"], stopped.Select(s => s.Kind + (s.Text is { } t ? $":{t}@{s.ElementId}" : "")));

        // Tab that keeps the focus (e.g. inserts a tab character elsewhere) is recorded.
        var other = new FakeRecorderClient(2);
        await _recorder.StartAsync(other);
        _elements.Focused = () => FakeElementService.Located(3);
        Field(3);
        _platform.Click(40, Y(3));
        _platform.Key(RecorderKeys.Tab);
        var again = await _recorder.StopAsync(other);
        Assert.Equal(["Click", "SendKeys"], again.Select(s => s.Kind.ToString()));
        Assert.Equal("Tab", again[1].Keys);
    }

    [Fact]
    public async Task Space_on_a_button_is_a_key_press()
    {
        _elements.Focused = () => FakeElementService.Located(4);
        await StartAsync();
        _platform.Click(40, Y(4));
        _platform.Key(RecorderKeys.Space);
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(["Click", "SendKeys"], stopped.Select(s => s.Kind.ToString()));
        Assert.Equal("Space", stopped[1].Keys);
    }

    [Fact]
    public async Task Without_a_generator_the_selector_comes_from_the_saved_chain_and_is_unverified()
    {
        await _recorder.DisposeAsync();
        _recorder = Create(withSelectors: false);
        await StartAsync();
        _platform.Click(40, Y(3));
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 1 && s[0].Selector is not null);
        Assert.Equal("""window[aid="FakeWindow"] >> button[aid="el3"]""", steps[0].Selector);
        Assert.True(steps[0].Unverified);
        Assert.Contains(RecorderService.WarningUnverified, steps[0].Warnings);
    }

    [Fact]
    public async Task A_fresh_hover_is_reused_for_the_click()
    {
        var lookups = 0;
        _elements.Override = (x, y) =>
        {
            Interlocked.Increment(ref lookups);
            return Task.FromResult<Elements.LocatedNode?>(FakeElementService.Located(y / 100));
        };
        await StartAsync();
        _platform.Move(40, Y(2));
        await WaitAsync(() => Volatile.Read(ref lookups) == 1);
        _platform.Click(42, Y(2) + 2, afterMs: 40);
        var steps = await _owner.WaitForStepsAsync(s => s.Count == 1);
        Assert.Equal("e:102", steps[0].ElementId);
        Assert.Equal(1, Volatile.Read(ref lookups));

        // Older than 150 ms or farther than 4 px: a new hit test.
        _platform.Click(42, Y(2) + 2, afterMs: 600);
        await _owner.WaitForStepsAsync(s => s.Count == 2);
        Assert.Equal(2, Volatile.Read(ref lookups));
    }

    [Fact]
    public async Task Pause_removes_the_hooks_and_flushes_the_field_resume_installs_them_again()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("ab");
        SetValue(1, "ab");
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        await _recorder.PauseAsync(_owner);
        Assert.False(_platform.HooksInstalled);
        Assert.True(_platform.Badge);
        Assert.Equal(["Click", "Type"], _owner.Steps.Select(s => s.Kind.ToString()));
        await _recorder.ResumeAsync(_owner);
        Assert.True(_platform.HooksInstalled);
        Assert.False(_platform.Badge);
        Assert.Equal(2, _platform.StartCount);
        _platform.Click(40, Y(2));
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(3, stopped.Count);
        Assert.Equal([RecorderState.Recording, RecorderState.Paused, RecorderState.Recording, RecorderState.Stopped], _owner.States);
        Assert.False(_platform.HooksInstalled);
        Assert.Null(_platform.Badge);
        Assert.False(_exclusion.IsRecording);
    }

    [Fact]
    public async Task Only_the_owner_controls_the_recording()
    {
        await StartAsync();
        var other = new FakeRecorderClient(2);
        await Assert.ThrowsAsync<PickerBusyException>(() => _recorder.StartAsync(other));
        await Assert.ThrowsAsync<RecorderNotActiveException>(() => _recorder.PauseAsync(other));
        await Assert.ThrowsAsync<RecorderNotActiveException>(() => _recorder.StopAsync(other));
        await _recorder.OnClientDisconnectedAsync(other);
        Assert.True(_recorder.IsActive);
    }

    [Fact]
    public async Task The_owners_disconnect_removes_the_hooks_at_once_without_notifications()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("abc");
        var before = _owner.All.Count;
        await _recorder.OnClientDisconnectedAsync(_owner);
        Assert.False(_platform.HooksInstalled);
        Assert.Null(_platform.Badge);
        Assert.False(_recorder.IsActive);
        Assert.False(_exclusion.IsRecording);
        await Task.Delay(100);
        Assert.Equal(before, _owner.All.Count); // no flush, no state notification
    }

    [Fact]
    public async Task An_unreachable_owner_ends_the_recording()
    {
        await StartAsync();
        _owner.Fail = true;
        _platform.Click(40, Y(1));
        await WaitAsync(() => !_recorder.IsActive);
        Assert.False(_platform.HooksInstalled);
    }

    [Fact]
    public async Task Recorder_picker_and_executed_actions_exclude_each_other()
    {
        await StartAsync();
        var e = Assert.Throws<PickerBusyException>(_exclusion.EnterPicker);
        Assert.Equal(InputExclusion.RecorderActive, e.Reason);
        Assert.Throws<PickerBusyException>(() => _exclusion.EnterAction());
        await _recorder.StopAsync(_owner);

        _exclusion.EnterPicker();
        await Assert.ThrowsAsync<PickerBusyException>(StartAsync);
        _exclusion.ExitPicker();
        using (_exclusion.EnterAction())
        {
            await Assert.ThrowsAsync<PickerBusyException>(StartAsync);
        }

        await StartAsync();
        Assert.True(_recorder.IsActive);
    }

    [Fact]
    public async Task Stop_flushes_the_field_and_returns_every_step_with_selectors()
    {
        Field(1);
        await StartAsync();
        _platform.Click(40, Y(1));
        _platform.Type("q");
        SetValue(1, "q");
        var stopped = await _recorder.StopAsync(_owner);
        Assert.Equal(2, stopped.Count);
        Assert.All(stopped, s => Assert.NotNull(s.Selector));
        Assert.Equal([1, 2], stopped.Select(s => s.Id));
        Assert.Equal(RecorderState.Stopped, _owner.States[^1]);
    }

    [Fact]
    public async Task Log_lines_never_carry_typed_text()
    {
        Field(1, value: null);
        await StartAsync();
        _platform.Click(40, Y(1));
        await _owner.WaitForStepsAsync(s => s.Count == 1);
        _platform.Type("Zebra");
        await _recorder.StopAsync(_owner);
        Assert.Contains("Zebra", _owner.Steps.Single(s => s.Kind == RecordedStepKind.Type).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zebra", Log, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("condition not met");
            }

            await Task.Delay(10);
        }
    }
}
