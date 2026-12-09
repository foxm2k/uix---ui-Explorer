using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows.Input;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Actions;

/// <summary>
/// Hardware input against a recording injector (SPEC-PHASE4 §5.9, §14, CLAUDE.md invariant 20): one batch per click, normalised
/// coordinates, key-ups even on failures, abort on physical input, D1 foreground activation, UIPI, locked desktop and picker.
/// Nothing here reaches <c>SendInput</c>.
/// </summary>
public sealed class HardwareExecutorTests
{
    private const NativeMouseFlags Abs = NativeMouseFlags.Absolute | NativeMouseFlags.VirtualDesk;

    private readonly FakeActionPlatform _platform = new();
    private readonly FakeHardware _hardware;
    private readonly FakeActionDriver _driver = new();
    private readonly FakeTargetControl _control = new();
    private readonly StringWriter _logText = new();
    private bool _picker;

    public HardwareExecutorTests()
    {
        _hardware = new FakeHardware(_platform);
        _control.Hardware = _hardware;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HardwareExecutor Executor(ActionPolicy? policy = null, TimeSpan? settle = null) => new(
        _hardware, _platform, [_driver], _ => _control, policy ?? Policy(), new TextWriterLog(_logText), () => _picker)
    {
        StableInterval = TimeSpan.Zero,
        SettleTimeout = settle ?? TimeSpan.FromMilliseconds(60),
    };

    private static ActionPolicy Policy(bool hardware = true, bool restoreCursor = true) => new()
    {
        Enabled = true,
        AllowHardware = hardware,
        RestoreCursor = restoreCursor,
    };

    private static FakeNode Button() => new FakeNode("button", ("name", "OK")).At(100, 200, 80, 30);

    private static FakeNode Edit() => new FakeNode("edit", ("name", "Name")).At(300, 400, 200, 24);

    private static ActionPlan Hardware(ActionKind kind) => new(ActionMode.Hardware, ActionPlanner.HardwareMethod(kind)!);

    private ValueTask<ActionExecution> RunAsync(INode node, ActionRequest request, HardwareExecutor? executor = null) =>
        (executor ?? Executor()).ExecuteAsync(node, request, Hardware(request.Kind), Ct);

    [Fact]
    public async Task A_click_is_one_batch_at_the_normalised_centre_and_the_cursor_returns()
    {
        _hardware.Cursor = new ActionPoint(5, 7);
        var node = Button();
        var result = await RunAsync(node, new ActionRequest { Kind = ActionKind.Click });

        var batch = Assert.Single(_hardware.Batches.Take(1));
        var x = InputBatches.Normalize(140, 0, 1920);
        var y = InputBatches.Normalize(215, 0, 1080);
        Assert.Equal(
            [NativeInput.Mouse(x, y, NativeMouseFlags.Move | Abs), NativeInput.Mouse(x, y, NativeMouseFlags.LeftDown | Abs), NativeInput.Mouse(x, y, NativeMouseFlags.LeftUp | Abs)],
            batch);

        // The second batch is the injected cursor restore (never SetCursorPos, so hooks do not see "physical" input).
        Assert.Equal(2, _hardware.Batches.Count);
        Assert.Equal(new ActionPoint(5, 7), _hardware.Cursor);
        Assert.Empty(_hardware.Pressed);
        Assert.Null(result.Verified);
        Assert.Empty(result.Warnings ?? []);
    }

    /// <summary>
    /// NFR SPEC-PHASE4 §13: from "ready" (the executor gets the resolved target) to the injected click batch p95 ≤ 100 ms, with the
    /// real 50-ms stability re-check directly before the batch (the fake injector stands in for <c>SendInput</c>). The input watch
    /// (the only hook besides the picker's) exists once per action, never before it.
    /// </summary>
    [Fact]
    [Trait("Category", "Performance")]
    public async Task NFR_a_hardware_click_reaches_the_injector_within_100_ms_p95()
    {
        var executor = new HardwareExecutor(_hardware, _platform, [_driver], _ => _control, Policy(), new TextWriterLog(_logText), () => _picker);
        Assert.Equal(TimeSpan.FromMilliseconds(50), executor.StableInterval);
        Assert.Equal(0, _hardware.Watches);
        var samples = new List<double>();
        for (var i = 0; i < 22; i++)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            double? injected = null;
            _hardware.OnInject = _ => injected ??= stopwatch.Elapsed.TotalMilliseconds;
            await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }, executor);
            if (i >= 2)
            {
                samples.Add(injected ?? double.MaxValue);
            }
        }

        samples.Sort();
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        Assert.True(p95 <= 100, $"ready → click batch p95 {p95:0.0} ms (median {samples[samples.Count / 2]:0.0} ms)");
        Assert.Equal(22, _hardware.Watches);
    }

    [Fact]
    public async Task The_cursor_stays_where_the_click_left_it_without_restore()
    {
        _hardware.Cursor = new ActionPoint(5, 7);
        await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }, Executor(Policy(restoreCursor: false)));
        Assert.Single(_hardware.Batches);
        Assert.Equal(new ActionPoint(140, 215), _hardware.Cursor);
    }

    [Fact]
    public async Task Offsets_buttons_double_clicks_and_modifiers_go_into_the_same_batch()
    {
        await RunAsync(Button(), new ActionRequest
        {
            Kind = ActionKind.Click,
            Button = ClickButton.Right,
            ClickCount = 2,
            Modifiers = KeyModifiers.Ctrl | KeyModifiers.Shift,
            Offset = new ActionPoint(3, 4),
        });

        var batch = _hardware.Batches[0];
        Assert.Equal(9, batch.Count);
        Assert.Equal(NativeInput.Key(KeyboardMap.Control, up: false), batch[0]);
        Assert.Equal(NativeInput.Key(KeyboardMap.Shift, up: false), batch[1]);
        Assert.Equal((InputBatches.Normalize(103, 0, 1920), InputBatches.Normalize(204, 0, 1080)), (batch[2].Dx, batch[2].Dy));
        Assert.Equal(2, batch.Count(i => i.MouseFlags == (NativeMouseFlags.RightDown | Abs)));
        Assert.Equal(NativeInput.Key(KeyboardMap.Control, up: true), batch[^1]);
        Assert.Empty(_hardware.Pressed);
    }

    [Fact]
    public async Task An_offset_outside_the_element_clicks_nothing()
    {
        await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click, Offset = new ActionPoint(500, 4) }));
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task A_covered_element_is_not_clicked()
    {
        var node = Button();
        _driver.Configure(node, s => s.Occluded = true);
        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(async () => await RunAsync(node, new ActionRequest { Kind = ActionKind.Click }));
        Assert.Equal("occluded", ex.Reason);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task An_element_that_moves_right_before_the_batch_is_not_clicked()
    {
        var node = Button();
        var reads = 0;
        _driver.BeforeRead = (n, _) =>
        {
            if (++reads == 2)
            {
                ((FakeNode)n).At(160, 200, 80, 30);
            }

            return Task.CompletedTask;
        };

        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(async () => await RunAsync(node, new ActionRequest { Kind = ActionKind.Click }));
        Assert.Equal("notStable", ex.Reason);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task A_locked_desktop_stops_before_any_input()
    {
        _hardware.Locked = true;
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }));
        Assert.Equal("desktopLocked", ex.Reason);
        Assert.False(ex.Partial);
        Assert.Empty(_hardware.Batches);
        Assert.Equal(0, _hardware.Watches);
    }

    [Fact]
    public async Task A_running_pick_stops_hardware_input()
    {
        _picker = true;
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }));
        Assert.Equal("pickerActive", ex.Reason);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task A_higher_integrity_target_is_refused_before_sending_uipi()
    {
        _platform.SetApp("fake.exe", FakeActionPlatform.High);
        await Assert.ThrowsAsync<ElementAccessDeniedException>(async () => await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }));
        Assert.Empty(_hardware.Batches);

        _platform.SetApp("fake.exe", FakeActionPlatform.Low); // lower is fine
        await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click });
        Assert.NotEmpty(_hardware.Batches);
    }

    [Fact]
    public async Task Physical_input_aborts_before_the_next_batch_and_releases_everything()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        var node = Edit();
        _hardware.OnInject = batch =>
        {
            // The user touches the mouse after the first text chunk.
            if (batch.Any(i => i.IsUnicode))
            {
                _hardware.Physical++;
            }
        };

        var text = new string('x', 100);
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = text }));
        Assert.Equal("userInput", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Single(_hardware.Batches, b => b.Any(i => i.IsUnicode)); // the remaining chunks were not sent
        Assert.Empty(_hardware.Pressed);
        Assert.DoesNotContain("x", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_modifier_the_user_holds_aborts_before_anything_is_sent()
    {
        _hardware.UserModifier = true;
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }));
        Assert.Equal("userInput", ex.Reason);
        Assert.False(ex.Partial);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task A_partly_inserted_batch_is_released_and_reported()
    {
        _hardware.InsertLimit = 3; // Ctrl down, Shift down, move – then Windows stops
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () =>
            await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click, Modifiers = KeyModifiers.Ctrl | KeyModifiers.Shift }));
        Assert.Equal("driverError", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Equal([NativeInput.Key(KeyboardMap.Shift, up: true), NativeInput.Key(KeyboardMap.Control, up: true)], _hardware.Batches[1]);
        Assert.Empty(_hardware.Pressed);
    }

    [Fact]
    public async Task Keys_are_released_when_the_injection_itself_throws()
    {
        _hardware.ThrowAfter = 2; // Ctrl down, Alt down, then an exception
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () =>
            await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click, Modifiers = KeyModifiers.Ctrl | KeyModifiers.Alt }));
        Assert.Equal("driverError", ex.Reason);
        Assert.True(ex.Partial);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Empty(_hardware.Pressed);
    }

    [Fact]
    public async Task Typing_in_front_replaces_the_content_and_verifies_it()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _control.Value = "alt";
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "Grüße 😀\nZeile 2" });

        Assert.Equal("Grüße 😀\nZeile 2", _control.Value);
        Assert.True(result.Verified);
        Assert.Null(result.Activation);
        Assert.Equal(1, _control.Focused);
        Assert.Empty(_hardware.Pressed);
        Assert.Equal(0, _hardware.SetForegroundCalls);
        Assert.DoesNotContain(_hardware.Batches, b => b.Any(i => i.Type == NativeInputType.Mouse)); // no click needed
    }

    [Fact]
    public async Task Appending_presses_ctrl_end_and_keeps_the_content()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _control.Value = "Hallo";
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = " Welt", Replace = false });
        Assert.Equal("Hallo Welt", _control.Value);
        Assert.True(result.Verified);
        Assert.Contains(_hardware.Batches, b => b.Contains(NativeInput.Key(KeyboardMap.KeyOf("End").Code, up: false, extended: true)));
    }

    [Fact]
    public async Task A_verify_mismatch_is_a_warning()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _control.Swallow = true; // the field drops the input (e.g. an input mask)
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "abc" });
        Assert.False(result.Verified);
        Assert.Contains(HardwareExecutor.VerifyMismatch, result.Warnings ?? []);
    }

    [Fact]
    public async Task Sensitive_targets_are_never_read_back()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        var node = Edit();
        _driver.Configure(node, s => s.Sensitive = true);
        var result = await RunAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "geheim" });
        Assert.Null(result.Verified);
        Assert.Equal(0, _control.Reads);
        Assert.Equal("geheim", _control.Value);
        Assert.DoesNotContain("geheim", _logText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_goes_out_in_chunks_of_at_most_32_units()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = new string('y', 70) });
        var chunks = _hardware.Batches.Where(b => b.Any(i => i.IsUnicode)).ToArray();
        Assert.Equal(3, chunks.Length);
        Assert.All(chunks, b => Assert.InRange(b.Count(i => i.IsUnicode && !i.IsKeyUp), 1, InputBatches.MaxTextChunk));
    }

    [Fact]
    public async Task D1_set_foreground_first()
    {
        _hardware.ForegroundPid = 1;
        _hardware.SetForegroundWorks = true;
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "a" });
        Assert.Equal("setForeground", result.Activation);
        Assert.Equal(1, _hardware.SetForegroundCalls);
        Assert.DoesNotContain(_hardware.Batches, b => b.Any(i => i.Type == NativeInputType.Mouse && i.MouseFlags.HasFlag(NativeMouseFlags.LeftDown)));
    }

    [Fact]
    public async Task D1_then_a_click_into_an_editable_target()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = true;
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "a" });
        Assert.Equal("click", result.Activation);
        var click = _hardware.Batches[0];
        Assert.Equal((InputBatches.Normalize(400, 0, 1920), InputBatches.Normalize(412, 0, 1080)), (click[0].Dx, click[0].Dy));
        Assert.Equal(0, _control.Focused); // the click set the caret
        Assert.Equal("a", _control.Value);
    }

    [Fact]
    public async Task D1_then_dead_caption_area_for_targets_that_must_not_be_clicked()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = true;
        _control.DeadCaption = [new ActionPoint(900, 15)];
        var node = Button();
        var result = await RunAsync(node, new ActionRequest { Kind = ActionKind.SendKeys, Keys = Keys("Ctrl+S") });
        Assert.Equal("titleBar", result.Activation);
        Assert.Equal((InputBatches.Normalize(900, 0, 1920), InputBatches.Normalize(15, 0, 1080)), (_hardware.Batches[0][0].Dx, _hardware.Batches[0][0].Dy));
        Assert.Equal(1, _control.Focused);
        Assert.Contains(_hardware.Batches, b => b.Contains(NativeInput.Key(KeyboardMap.KeyOf("S").Code, up: false)));
    }

    [Fact]
    public async Task D1_ends_with_foreground_denied_without_any_input()
    {
        _hardware.ForegroundPid = 1;
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () =>
            await RunAsync(Button(), new ActionRequest { Kind = ActionKind.SendKeys, Keys = Keys("Enter") }));
        Assert.Equal("foregroundDenied", ex.Reason);
        Assert.Contains("mode: semantic", ex.Message, StringComparison.Ordinal);
        Assert.False(ex.Partial);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task A_click_that_does_not_activate_reports_foreground_denied_with_the_activation()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = false;
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "a" }));
        Assert.Equal("foregroundDenied", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Equal("click", ex.Activation);
        Assert.DoesNotContain(_hardware.Batches, b => b.Any(i => i.IsUnicode));
    }

    [Fact]
    public async Task Losing_the_foreground_mid_text_stops_the_remaining_keys()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _hardware.OnInject = batch =>
        {
            if (batch.Any(i => i.IsUnicode))
            {
                _hardware.ForegroundPid = 1; // another window popped up
            }
        };

        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () =>
            await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = new string('z', 40) }));
        Assert.Equal("foregroundDenied", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Single(_hardware.Batches, b => b.Any(i => i.IsUnicode));
    }

    [Fact]
    public async Task Chords_are_sent_one_batch_each_with_their_modifiers()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.SendKeys, Keys = Keys("Ctrl+Shift+Left Tab*2 F5") });
        var chords = _hardware.Batches.ToArray();
        Assert.Equal(3, chords.Length);
        Assert.Equal(
            [NativeInput.Key(KeyboardMap.Control, false), NativeInput.Key(KeyboardMap.Shift, false), NativeInput.Key(0x25, false, true), NativeInput.Key(0x25, true, true),
             NativeInput.Key(KeyboardMap.Shift, true), NativeInput.Key(KeyboardMap.Control, true)],
            chords[0]);
        Assert.Equal(4, chords[1].Count);
        Assert.Equal(NativeInput.Key(0x74, false), chords[2][0]);
        Assert.Empty(_hardware.Pressed);
        Assert.DoesNotContain(_hardware.Batches.SelectMany(b => b), i => i.VirtualKey is KeyboardMap.LeftWindows or KeyboardMap.RightWindows);
    }

    [Fact]
    public async Task Cancelling_between_chunks_reports_a_partial_cancel()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _hardware.OnInject = batch =>
        {
            if (batch.Any(i => i.IsUnicode))
            {
                cts.Cancel();
            }
        };

        var node = Edit();
        var request = new ActionRequest { Kind = ActionKind.Type, Text = new string('q', 50) };
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await Executor().ExecuteAsync(node, request, Hardware(ActionKind.Type), cts.Token));
        Assert.Equal("cancelled", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Empty(_hardware.Pressed);
    }

    [Fact]
    public async Task Hardware_actions_run_one_after_the_other()
    {
        var executor = Executor();
        var inside = 0;
        var maxInside = 0;
        _hardware.OnInjectAsync = async _ =>
        {
            var now = Interlocked.Increment(ref inside);
            maxInside = Math.Max(maxInside, now);
            await Task.Delay(20, Ct);
            Interlocked.Decrement(ref inside);
        };

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click }, executor).AsTask()));
        Assert.Equal(1, maxInside);
        Assert.Equal(8, _hardware.Batches.Count); // click + cursor restore each
    }

    [Fact]
    public async Task An_element_out_of_view_is_scrolled_first()
    {
        var node = Button().At(100, 2000, 80, 30);
        _driver.Configure(node, s => s.CanScrollIntoView = true);
        _control.OnScroll = () => node.At(100, 500, 80, 30);
        await RunAsync(node, new ActionRequest { Kind = ActionKind.Click });
        Assert.Equal(1, _control.Scrolls);
        Assert.Equal(InputBatches.Normalize(515, 0, 1080), _hardware.Batches[0][0].Dy);
    }

    [Fact]
    public async Task A_click_that_leaves_another_app_in_front_warns()
    {
        _hardware.ForegroundPid = 1;
        var result = await RunAsync(Button(), new ActionRequest { Kind = ActionKind.Click });
        Assert.Contains(HardwareExecutor.ForegroundChanged, result.Warnings ?? []);
    }

    [Fact]
    public async Task A_window_that_comes_to_the_front_a_little_later_is_not_denied()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivatesAfterReads = 1; // SendInput returns before Windows processed the click: the first check still sees the old window
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "a" });
        Assert.Equal("click", result.Activation);
        Assert.Equal("a", _control.Value);
    }

    [Fact]
    public async Task The_value_is_polled_until_the_typed_keys_arrived()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _control.Value = "alt";
        _control.ReadLag = 2; // the first reads after input still see the old content
        // The lag counts reads, so the timeout only has to be long enough for three of them on a saturated machine.
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "neu" }, Executor(settle: TimeSpan.FromSeconds(10)));
        Assert.True(result.Verified);
        Assert.Empty(result.Warnings ?? []);
    }

    [Fact]
    public async Task An_unreadable_field_after_typing_is_not_verified_but_no_error()
    {
        _hardware.ForegroundPid = FakeActionPlatform.AppPid;
        _control.FailReadsAfterInput = true;
        var result = await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "abc", Replace = false });
        Assert.Null(result.Verified);
        Assert.Equal("abc", _control.Value);
    }

    [Fact]
    public async Task Cancelling_after_the_activation_click_is_a_partial_cancel_with_the_activation()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = true;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _control.OnFocus = () => cts.Cancel(); // e.g. the client gives up while the button is being focused
        var node = Button();
        _control.DeadCaption = [new ActionPoint(900, 15)];
        var request = new ActionRequest { Kind = ActionKind.SendKeys, Keys = Keys("Enter") };
        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () =>
            await Executor().ExecuteAsync(node, request, Hardware(ActionKind.SendKeys), cts.Token));
        Assert.Equal("cancelled", ex.Reason);
        Assert.True(ex.Partial);
        Assert.Equal("titleBar", ex.Activation);
        Assert.DoesNotContain(_hardware.Batches, b => b.Any(i => i.VirtualKey == KeyboardMap.Return));
    }

    [Fact]
    public async Task The_activation_click_into_the_target_checks_stability_first()
    {
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = true;
        var node = Edit();
        var reads = 0;
        _driver.BeforeRead = (n, _) =>
        {
            if (++reads == 2)
            {
                ((FakeNode)n).At(320, 400, 200, 24);
            }

            return Task.CompletedTask;
        };

        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(async () => await RunAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "a" }));
        Assert.Equal("notStable", ex.Reason);
        Assert.Empty(_hardware.Batches);
    }

    [Fact]
    public async Task After_physical_input_the_cursor_is_left_to_the_user()
    {
        _hardware.Cursor = new ActionPoint(5, 7);
        _hardware.ForegroundPid = 1;
        _hardware.ClickActivates = true;
        _hardware.OnInject = batch =>
        {
            if (batch.Any(i => i.Type == NativeInputType.Mouse))
            {
                _hardware.Physical++; // the user grabs the mouse right after the activation click
            }
        };

        var ex = await Assert.ThrowsAsync<ActionFailedException>(async () => await RunAsync(Edit(), new ActionRequest { Kind = ActionKind.Type, Text = "a" }));
        Assert.Equal("userInput", ex.Reason);
        Assert.Single(_hardware.Batches); // only the activation click, no cursor restore
        Assert.Equal(new ActionPoint(400, 412), _hardware.Cursor);
    }

    [Fact]
    public void The_keyboard_map_knows_exactly_the_keys_of_the_grammar()
    {
        Assert.Equal(KeyChordParser.Keys.Order(StringComparer.Ordinal), KeyboardMap.Names.Order(StringComparer.Ordinal));
        Assert.Equal(InputModifiers.Ctrl, (InputModifiers)(int)KeyModifiers.Ctrl);
        Assert.Equal(InputModifiers.Shift, (InputModifiers)(int)KeyModifiers.Shift);
        Assert.Equal(InputModifiers.Alt, (InputModifiers)(int)KeyModifiers.Alt);
    }

    private static KeySequence Keys(string text) => KeyChordParser.Parse(text).Sequence!;

    /// <summary>Records batches; models the cursor, held keys, the foreground and a text field that receives the keys.</summary>
    private sealed class FakeHardware(FakeActionPlatform platform) : IHardwarePlatform
    {
        private readonly HashSet<ushort> _pressed = [];
        private readonly HashSet<NativeMouseFlags> _buttons = [];

        public List<IReadOnlyList<NativeInput>> Batches { get; } = [];

        public IReadOnlyCollection<object> Pressed => [.. _pressed.Select(k => (object)k), .. _buttons.Select(b => (object)b)];

        public ActionPoint Cursor { get; set; } = new(1, 1);

        public bool Locked { get; set; }

        public int ForegroundPid { get; set; } = FakeActionPlatform.AppPid;

        public bool SetForegroundWorks { get; set; }

        public int SetForegroundCalls { get; private set; }

        /// <summary>A real click into the target window brings it to the front.</summary>
        public bool ClickActivates { get; set; }

        /// <summary>
        /// The click activates the target, but only after this many foreground reads (Windows processes injected input
        /// asynchronously). Counted, not timed: a wall-clock delay raced the executor's settle deadline under parallel test load.
        /// </summary>
        public int? ClickActivatesAfterReads { get; set; }

        private int _activationReadsLeft;

        public bool UserModifier { get; set; }

        public int Physical { get; set; }

        public int Watches { get; private set; }

        public int? InsertLimit { get; set; }

        public int? ThrowAfter { get; set; }

        public Action<IReadOnlyList<NativeInput>>? OnInject { get; set; }

        public Func<IReadOnlyList<NativeInput>, Task>? OnInjectAsync { get; set; }

        public Action<NativeInput>? Receiver { get; set; }

        public bool IsDesktopLocked() => Locked;

        public int ForegroundProcessId()
        {
            var pid = ForegroundPid;
            if (_activationReadsLeft > 0 && --_activationReadsLeft == 0)
            {
                ForegroundPid = FakeActionPlatform.AppPid;
            }

            return pid;
        }

        public bool TrySetForeground(long topLevelWindow)
        {
            SetForegroundCalls++;
            if (SetForegroundWorks)
            {
                ForegroundPid = platform.ProcessOfWindow(topLevelWindow);
            }

            return SetForegroundWorks;
        }

        public ActionPoint CursorPosition() => Cursor;

        public bool UserHoldsModifier() => UserModifier;

        public Task<IUserInputMonitor> WatchAsync()
        {
            Watches++;
            return Task.FromResult<IUserInputMonitor>(new Monitor(this));
        }

        public async Task<int> InjectAsync(IReadOnlyList<NativeInput> batch)
        {
            if (OnInjectAsync is { } before)
            {
                await before(batch);
            }

            lock (Batches)
            {
                Batches.Add(batch);
            }

            var limit = Math.Min(batch.Count, InsertLimit ?? int.MaxValue);
            InsertLimit = null; // only the first batch is cut short
            for (var i = 0; i < limit; i++)
            {
                if (ThrowAfter == i)
                {
                    ThrowAfter = null;
                    throw new InvalidOperationException("SendInput failed");
                }

                Apply(batch[i]);
            }

            OnInject?.Invoke(batch);
            return limit;
        }

        private void Apply(NativeInput input)
        {
            if (input.Type == NativeInputType.Mouse)
            {
                var screen = platform.VirtualScreen;
                Cursor = new ActionPoint(
                    InputBatches.Denormalize(input.Dx, screen.X, screen.Width), InputBatches.Denormalize(input.Dy, screen.Y, screen.Height));
                foreach (var (down, up) in new[] { (NativeMouseFlags.LeftDown, NativeMouseFlags.LeftUp), (NativeMouseFlags.RightDown, NativeMouseFlags.RightUp), (NativeMouseFlags.MiddleDown, NativeMouseFlags.MiddleUp) })
                {
                    if (input.MouseFlags.HasFlag(down))
                    {
                        _buttons.Add(down);
                        if (ClickActivates)
                        {
                            ForegroundPid = FakeActionPlatform.AppPid;
                        }
                        else if (ClickActivatesAfterReads is { } reads)
                        {
                            _activationReadsLeft = reads;
                        }
                    }

                    if (input.MouseFlags.HasFlag(up))
                    {
                        _buttons.Remove(down);
                    }
                }

                return;
            }

            if (!input.IsUnicode)
            {
                if (input.IsKeyUp)
                {
                    _pressed.Remove(input.VirtualKey);
                }
                else
                {
                    _pressed.Add(input.VirtualKey);
                }
            }

            Receiver?.Invoke(input);
        }

        private sealed class Monitor(FakeHardware owner) : IUserInputMonitor
        {
            public int Count => owner.Physical;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>A text field (receives the injected keys) plus the scroll/focus/caption helpers of the semantic driver.</summary>
    private sealed class FakeTargetControl : IActionTargetControl
    {
        private bool _ctrl;
        private bool _selectAll;

        public FakeHardware? Hardware
        {
            set => value!.Receiver = Receive;
        }

        public string Value { get; set; } = "";

        public bool Swallow { get; set; }

        public int Reads { get; private set; }

        public int Focused { get; private set; }

        public int Scrolls { get; private set; }

        public Action? OnScroll { get; set; }

        public IReadOnlyList<ActionPoint> DeadCaption { get; set; } = [];

        /// <summary>Reads right after input still return the content from before it (input queue vs. sent message).</summary>
        public int ReadLag { get; set; }

        /// <summary>Reads fail once input arrived (the field went away).</summary>
        public bool FailReadsAfterInput { get; set; }

        public Action? OnFocus { get; set; }

        private string? _stale;
        private int _lagLeft;
        private bool _gotInput;

        public ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken)
        {
            Scrolls++;
            OnScroll?.Invoke();
            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
        {
            Focused++;
            OnFocus?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(true);
        }

        public ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken)
        {
            Reads++;
            if (FailReadsAfterInput && _gotInput)
            {
                throw new ElementStaleException("gone");
            }

            if (_lagLeft > 0)
            {
                _lagLeft--;
                return ValueTask.FromResult(_stale);
            }

            return ValueTask.FromResult<string?>(Value);
        }

        public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
            ValueTask.FromResult(DeadCaption);

        private void Receive(NativeInput input)
        {
            if (_lagLeft == 0)
            {
                _stale = Value;
            }

            _lagLeft = ReadLag;
            _gotInput = true;
            if (input.IsKeyUp)
            {
                if (input.VirtualKey == KeyboardMap.Control)
                {
                    _ctrl = false;
                }

                return;
            }

            if (Swallow)
            {
                return;
            }

            switch (input)
            {
                case { IsUnicode: true }:
                    Value += (char)input.Scan;
                    break;
                case { VirtualKey: KeyboardMap.Control }:
                    _ctrl = true;
                    break;
                case { VirtualKey: 0x41 } when _ctrl:
                    _selectAll = true;
                    break;
                case { VirtualKey: KeyboardMap.Delete } when _selectAll:
                    Value = "";
                    _selectAll = false;
                    break;
                case { VirtualKey: KeyboardMap.Return }:
                    Value += "\n";
                    break;
            }
        }
    }
}
