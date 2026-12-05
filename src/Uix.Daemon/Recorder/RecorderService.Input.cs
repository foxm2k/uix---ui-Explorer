using Uix.Core.Actions;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Recorder;

/// <summary>Event handling of the recorder: clicks, field texts and named keys (SPEC-PHASE5 §6.2). Runs only on the event loop.</summary>
public sealed partial class RecorderService
{
    // ---------------------------------------------------------------- mouse

    private async Task OnMouseDownAsync(RecorderSession session, RecorderInputEvent input, CancellationToken ct)
    {
        if (input.Button == RecorderMouseButton.Middle)
        {
            return; // not recorded (SPEC-PHASE5 §6.2); its release is ignored as well
        }

        // Clicks on blocked processes (Uix, the Inspector with its WebView2, sign-in UI) are ignored completely.
        if (targets.IsBlocked(platform.RootProcessAt(input.X, input.Y)))
        {
            // Typing goes there next (e.g. the Inspector's own fields): the field ends, keys are not attributed to it any more.
            await EndInputContextAsync(session, ct).ConfigureAwait(false);
            session.Pending = new PendingClick(input.Button, input.X, input.Y, input.TimeMs, null, session.Held, Ignored: true);
            return;
        }

        var target = await ResolveAtAsync(session, input.X, input.Y, input.TimeMs, ct).ConfigureAwait(false);
        if (target is not null)
        {
            _ = ClassOf(session, target); // classification starts at the click (SPEC-PHASE5 §6.4)
        }

        // A click elsewhere ends the field being typed into: its text is read now, before the click's step.
        if (session.Field is { } field && (target is null || field.Target?.Identity != target.Identity))
        {
            await FlushFieldAsync(session, ct).ConfigureAwait(false);
        }

        session.Pending = new PendingClick(input.Button, input.X, input.Y, input.TimeMs, target, session.Held, Ignored: false);
        session.InputWindow = platform.RootWindowAt(input.X, input.Y);
    }

    /// <summary>
    /// The user's input goes somewhere else now (a blocked process, another window, Alt+Tab, a Windows-key chord): the field being
    /// typed into ends (its step first) and later keys are not attributed to the last click.
    /// </summary>
    private async Task EndInputContextAsync(RecorderSession session, CancellationToken ct)
    {
        await FlushFieldAsync(session, ct).ConfigureAwait(false);
        session.LastClickTarget = null;
        session.LastClick = null;
        session.LastKeys = null;
        session.InputWindow = 0;
    }

    /// <summary>
    /// Checks the foreground window of a key (invariants 19/23): keys into blocked processes (the Inspector's own fields, sign-in UI)
    /// are ignored completely; a key in another window than the current input context ends that context first.
    /// </summary>
    /// <returns><c>false</c> if the key must be ignored.</returns>
    private async Task<bool> AcceptKeyWindowAsync(RecorderSession session, RecorderInputEvent input, CancellationToken ct)
    {
        var foreground = input.ForegroundWindow;
        if (foreground == 0)
        {
            return true; // not known (no foreground window): the focus checks decide
        }

        if (targets.IsBlocked(platform.ProcessOfWindow(foreground)))
        {
            if (session.InputWindow != 0 || session.Field is not null || session.LastClickTarget is not null)
            {
                await EndInputContextAsync(session, ct).ConfigureAwait(false);
            }

            return false;
        }

        if (session.InputWindow != 0 && session.InputWindow != foreground)
        {
            await EndInputContextAsync(session, ct).ConfigureAwait(false);
        }

        session.InputWindow = foreground;
        return true;
    }

    private void OnMouseUp(RecorderSession session, RecorderInputEvent input)
    {
        if (session.Pending is not { } pending || pending.Button != input.Button)
        {
            return;
        }

        session.Pending = null;
        if (pending.Ignored)
        {
            return;
        }

        var drag = platform.DragThreshold;
        if (Math.Abs(input.X - pending.X) > drag.Width || Math.Abs(input.Y - pending.Y) > drag.Height)
        {
            // Drags are not recorded (SPEC-PHASE5 §6.2); the previous step carries the warning.
            if (session.Last() is { } last)
            {
                UpdateStep(session, last.Id, s => s with { Warnings = With(s.Warnings, WarningDrag) });
            }

            log.Info("recorder: drag not recorded");
            return;
        }

        if (pending.Target is null)
        {
            log.Info($"recorder: no element at {pending.X},{pending.Y}; click not recorded");
            return;
        }

        session.LastClickTarget = pending.Target;
        session.ClickTargetConfirmed = true;
        session.LastKeys = null;
        if (pending.Button == RecorderMouseButton.Left && session.LastClick is { } previous
            && previous.Identity == pending.Target.Identity
            && Age(pending.TimeMs, previous.TimeMs) <= platform.DoubleClick.TimeMs
            && Math.Abs(pending.X - previous.X) <= platform.DoubleClick.Width / 2
            && Math.Abs(pending.Y - previous.Y) <= platform.DoubleClick.Height / 2
            && session.Last()?.Id == previous.StepId)
        {
            session.LastClick = null; // a third click starts a new step
            UpdateStep(session, previous.StepId, s => s with { Kind = RecordedStepKind.DoubleClick });
            return;
        }

        var step = NewStep(pending.Button == RecorderMouseButton.Right ? RecordedStepKind.RightClick : RecordedStepKind.Click, pending.Target) with
        {
            Modifiers = ModifierNames(pending.Modifiers),
        };
        var added = AddStep(session, step, pending.Target);
        session.LastClick = added is not null && pending.Button == RecorderMouseButton.Left
            ? new LastClick(added.Id, pending.Target.Identity, pending.X, pending.Y, pending.TimeMs)
            : null;
    }

    private static IReadOnlyList<string>? ModifierNames(KeyModifiers modifiers)
    {
        if (modifiers == KeyModifiers.None)
        {
            return null;
        }

        var names = new List<string>(3);
        if (modifiers.HasFlag(KeyModifiers.Ctrl))
        {
            names.Add("ctrl");
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            names.Add("shift");
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            names.Add("alt");
        }

        return names;
    }

    // ---------------------------------------------------------------- keys

    private static void Track(RecorderSession session, int vk, bool down)
    {
        if (RecorderKeys.IsShift(vk))
        {
            session.ShiftDown = down;
        }
        else if (RecorderKeys.IsCtrl(vk))
        {
            session.CtrlDown = down;
        }
        else if (RecorderKeys.IsAlt(vk))
        {
            session.AltDown = down;
        }
        else if (RecorderKeys.IsWin(vk))
        {
            session.WinDown = down;
        }
        else if (vk == RecorderKeys.CapsLock && down)
        {
            session.CapsLock = !session.CapsLock;
        }

        session.Held = (session.CtrlDown ? KeyModifiers.Ctrl : 0) | (session.ShiftDown ? KeyModifiers.Shift : 0) | (session.AltDown ? KeyModifiers.Alt : 0);
    }

    private static void OnKeyUp(RecorderSession session, RecorderInputEvent input) => Track(session, input.VirtualKey, down: false);

    private async Task OnKeyDownAsync(RecorderSession session, RecorderInputEvent input, CancellationToken ct)
    {
        var vk = input.VirtualKey;
        Track(session, vk, down: true);
        var held = session.Held;
        var kind = RecorderKeys.Classify(vk, held, session.WinDown, inField: true);
        if (kind == RecorderKeyClass.Modifier)
        {
            return;
        }

        if (!await AcceptKeyWindowAsync(session, input, ct).ConfigureAwait(false))
        {
            return;
        }

        switch (kind)
        {
            case RecorderKeyClass.Ignored:
                // Alt+Tab, Windows-key chords: the focus probably goes elsewhere, so the field and the click context end.
                await EndInputContextAsync(session, ct).ConfigureAwait(false);
                log.Info("recorder: a key chord was not recorded (Windows key, unnamed or blocked)");
                return;
            case RecorderKeyClass.Named:
                await OnNamedKeyAsync(session, vk, held, ct).ConfigureAwait(false);
                return;
        }

        // Printable or editing: the key belongs to a field.
        var field = await EnsureFieldAsync(session, ct).ConfigureAwait(false);
        if ((kind == RecorderKeyClass.Editing || vk == RecorderKeys.Space) && field.Target is not null
            && await WithinAsync(field.Classification, ClassifyBudget).ConfigureAwait(false) is { Redaction: null, Editable: false })
        {
            // Not a field (e.g. Space on a button, Delete in a list): the key is a key press.
            session.Field = field.Keys == 0 ? null : field;
            if (RecorderKeys.Classify(vk, held, session.WinDown, inField: false) == RecorderKeyClass.Named)
            {
                await OnNamedKeyAsync(session, vk, held, ct).ConfigureAwait(false);
            }

            return;
        }

        session.LastKeys = null;
        field.Keys++;
        field.LastKeyDeleted = vk is RecorderKeys.Backspace or RecorderKeys.Delete;
        UpdateMode(field);
        if (field.Mode == FieldMode.Translate)
        {
            if (kind == RecorderKeyClass.Printable)
            {
                field.Buffer.Append(field.Composer.Add(platform.Translate(vk, input.ScanCode, TranslatorModifiers(session), input.KeyboardLayout)));
            }
            else if (vk == RecorderKeys.Backspace && field.Buffer.Length > 0 && !field.Composer.HasPending)
            {
                field.Buffer.Length--;
            }
            else
            {
                field.Incomplete = true; // caret moves, Delete, clipboard: the translated text no longer matches
            }
        }
        else if (field.Mode == FieldMode.Unknown)
        {
            field.Incomplete = true; // only matters if the field turns out to need the translation fallback
        }

        if (field.Mode is FieldMode.Value or FieldMode.Unknown && field.Target is not null)
        {
            ScheduleSample(session, field);
        }
    }

    private static TranslatorModifiers TranslatorModifiers(RecorderSession session) =>
        (session.ShiftDown ? Platform.Windows.Input.TranslatorModifiers.Shift : 0)
        | (session.CtrlDown ? Platform.Windows.Input.TranslatorModifiers.Ctrl : 0)
        | (session.AltDown ? Platform.Windows.Input.TranslatorModifiers.Alt : 0)
        | (session.CapsLock ? Platform.Windows.Input.TranslatorModifiers.CapsLock : 0);

    private static void UpdateMode(FieldContext field)
    {
        if (field.Mode == FieldMode.Unknown && field.ModeProbe is { IsCompletedSuccessfully: true } probe)
        {
            field.Mode = probe.Result;
        }
    }

    /// <summary>
    /// The field the next key goes into: the current one, else the last clicked target if it is a field, else the focused element.
    /// Not a field or not classifiable: a context whose text is redacted (unknown targets never get text, D14).
    /// </summary>
    private async Task<FieldContext> EnsureFieldAsync(RecorderSession session, CancellationToken ct)
    {
        if (session.Field is { } current)
        {
            return current;
        }

        // The last click counts only while it still has the focus: after Enter or Tab the application may have moved it (e.g. to a
        // password field), and those keys must be classified for the new field.
        RecTarget? target = null;
        var clicked = await ClickContextAsync(session, ct).ConfigureAwait(false);
        if (clicked.Target is { } candidate && (await WithinAsync(ClassOf(session, candidate), ClassifyBudget).ConfigureAwait(false)).Editable)
        {
            target = candidate;
        }

        target ??= clicked.Focused ?? await FocusedAsync(session, ct).ConfigureAwait(false);
        var classification = target is null ? Task.FromResult(TargetClass.Unclassified) : ClassOf(session, target);
        var field = new FieldContext(target, classification);
        field.ModeProbe = ProbeModeAsync(field, session.Life.Token);
        session.Field = field;
        UpdateMode(field);
        if (field.Mode == FieldMode.Unknown && classification.IsCompleted)
        {
            // Classification is usually done (started at the click): wait briefly for the value probe so the first keys count.
            try
            {
                field.Mode = await field.ModeProbe.WaitAsync(ValueBudget, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        return field;
    }

    /// <summary>
    /// The target keys go to after the last click: the clicked element right after a click; after a field ended by a named key only
    /// while it still has the focus (else the focused element decides, e.g. a password field the application moved the focus to).
    /// </summary>
    private async Task<(RecTarget? Target, RecTarget? Focused)> ClickContextAsync(RecorderSession session, CancellationToken ct)
    {
        if (session.LastClickTarget is not { } clicked)
        {
            return (null, null);
        }

        if (session.ClickTargetConfirmed)
        {
            return (clicked, null);
        }

        var focused = await FocusedAsync(session, ct).ConfigureAwait(false);
        return StillFocused(clicked, focused) ? (clicked, focused) : (null, focused);
    }

    /// <summary>
    /// Whether a clicked target still has the focus: no focus known, the same element, or the focused element covers its centre
    /// (foreign content such as Java or CDP in a UIA host, whose focus UIA only sees as the host element).
    /// </summary>
    internal static bool StillFocused(RecTarget clicked, RecTarget? focused)
    {
        if (focused is null || focused.Identity == clicked.Identity)
        {
            return true;
        }

        if (clicked.Node.Rect is not { } rect || focused.Node.Rect is not { } host)
        {
            return false;
        }

        var cx = rect.X + (rect.Width / 2);
        var cy = rect.Y + (rect.Height / 2);
        return cx >= host.X && cx < host.X + host.Width && cy >= host.Y && cy < host.Y + host.Height;
    }

    /// <summary>Value mode if the field's value can be read, the translation fallback if not (only for non-sensitive fields).</summary>
    private async Task<FieldMode> ProbeModeAsync(FieldContext field, CancellationToken ct)
    {
        var classification = await WithinAsync(field.Classification, ClassifyBudget).ConfigureAwait(false);
        if (classification.Redaction is not null || !classification.Editable || field.Target is null)
        {
            return FieldMode.Redacted;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ValueBudget);
        var value = await targets.ReadValueAsync(field.Target.Node.ElementId, budget.Token).ConfigureAwait(false);
        return value.Sensitive ? FieldMode.Redacted : value.Supported ? FieldMode.Value : FieldMode.Translate;
    }

    /// <summary>Samples the value <see cref="SampleDelay"/> after the last key (only for fields classified as not sensitive).</summary>
    private void ScheduleSample(RecorderSession session, FieldContext field)
    {
        field.SampleCts?.Cancel();
        field.SampleCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(session.Life.Token);
        field.SampleCts = cts;
        _ = SampleAsync(field, cts.Token);
    }

    private async Task SampleAsync(FieldContext field, CancellationToken ct)
    {
        try
        {
            await Task.Delay(SampleDelay, ct).ConfigureAwait(false);
            var mode = field.ModeProbe is { } probe ? await probe.WaitAsync(ct).ConfigureAwait(false) : FieldMode.Unknown;
            if (mode != FieldMode.Value || field.Target is null)
            {
                return;
            }

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(ValueBudget);
            var keys = field.Keys;
            var value = await targets.ReadValueAsync(field.Target.Node.ElementId, budget.Token).ConfigureAwait(false);
            if (value is { Supported: true, Sensitive: false })
            {
                field.Sample = new FieldSample(value.Value ?? string.Empty, keys);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            log.Info($"recorder: value sample failed ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// Ends the current field: reads its value (D14) and adds a <c>type</c> step, or a redacted one for sensitive, protected or
    /// unknown targets. Nothing if no key changed it.
    /// </summary>
    private async Task FlushFieldAsync(RecorderSession session, CancellationToken ct)
    {
        if (session.Field is not { } field)
        {
            return;
        }

        session.Field = null;
        if (field.Target is not null)
        {
            session.LastClickTarget = field.Target; // keys after the field (Enter, arrows) go to it while it keeps the focus
            session.ClickTargetConfirmed = false;
        }

        field.SampleCts?.Cancel();
        field.SampleCts?.Dispose();
        field.SampleCts = null;
        if (field.Keys == 0)
        {
            return;
        }

        var classification = await WithinAsync(field.Classification, ClassifyBudget).ConfigureAwait(false);
        var mode = field.ModeProbe is { } probe ? await WithinModeAsync(probe).ConfigureAwait(false) : FieldMode.Redacted;
        var step = NewStep(RecordedStepKind.Type, field.Target);
        if (classification.Redaction is { } reason || mode is FieldMode.Redacted or FieldMode.Unknown)
        {
            AddStep(session, step with
            {
                Redacted = true,
                RedactedReason = classification.Redaction ?? (classification.Editable ? RedactedReasons.Sensitive : RedactedReasons.Unclassified),
            }, field.Target);
            return;
        }

        if (mode == FieldMode.Translate)
        {
            var text = field.Buffer.ToString();
            field.Buffer.Clear();
            AddStep(session, step with
            {
                Text = text.Length > 0 ? text : null,
                Replace = false,
                Incomplete = field.Incomplete || field.Composer.HasPending ? true : null,
            }, field.Target);
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ValueBudget);
        var value = await targets.ReadValueAsync(field.Target!.Node.ElementId, budget.Token).ConfigureAwait(false);
        if (value.Sensitive)
        {
            AddStep(session, step with { Redacted = true, RedactedReason = RedactedReasons.Sensitive }, field.Target);
            return;
        }

        // The final read can miss (window closed by the key that ended the field) or find the field emptied by the application
        // (cleared on submit): then the last sample stands in, marked incomplete if keys came after it. An empty field after
        // Backspace/Delete is the user's own clearing: no step (and never the old text).
        string? textValue;
        if (value.Supported && !string.IsNullOrEmpty(value.Value))
        {
            textValue = value.Value;
        }
        else if (value.Supported && field.LastKeyDeleted)
        {
            textValue = null;
        }
        else if (field.Sample is { Value.Length: > 0 } sample)
        {
            textValue = sample.Value;
            if (sample.Keys < field.Keys)
            {
                step = step with { Incomplete = true };
            }
        }
        else
        {
            textValue = null;
        }

        if (string.IsNullOrEmpty(textValue))
        {
            log.Info("recorder: the field is empty; no type step");
            return;
        }

        if (textValue.Length > ProtocolTextLimit)
        {
            textValue = textValue[..ProtocolTextLimit];
            step = step with { Incomplete = true };
        }

        AddStep(session, step with { Text = textValue }, field.Target);
    }

    private const int ProtocolTextLimit = Protocol.ProtocolLimits.MaxTypeTextLength;

    private static async Task<FieldMode> WithinModeAsync(Task<FieldMode> probe)
    {
        try
        {
            return await probe.WaitAsync(ClassifyBudget + ValueBudget).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return FieldMode.Redacted;
        }
    }

    /// <summary>
    /// A named key or chord: ends the field (its text first), then a <c>sendKeys</c> step on the field or the focused element.
    /// Tab (and Shift+Tab) that moves the focus is navigation, not a step (SPEC-PHASE5 §6.2).
    /// </summary>
    private async Task OnNamedKeyAsync(RecorderSession session, int vk, KeyModifiers held, CancellationToken ct)
    {
        if (RecorderKeys.Chord(vk, held) is not { } chord)
        {
            return;
        }

        var target = session.Field?.Target;
        if (target is null)
        {
            var clicked = await ClickContextAsync(session, ct).ConfigureAwait(false);
            target = clicked.Target ?? clicked.Focused ?? await FocusedAsync(session, ct).ConfigureAwait(false);
        }

        await FlushFieldAsync(session, ct).ConfigureAwait(false);
        if (target is not null && targets.IsBlocked(target.Node.Pid))
        {
            return;
        }

        if (vk == RecorderKeys.Tab && (held & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            await Task.Delay(FocusSettle, ct).ConfigureAwait(false);
            var focused = await FocusedAsync(session, ct).ConfigureAwait(false);
            if (focused is not null && (target is null || focused.Identity != target.Identity))
            {
                _ = ClassOf(session, focused); // the next field is classified right away
                session.LastClickTarget = focused;
                session.ClickTargetConfirmed = true;
                session.LastKeys = null;
                return;
            }
        }

        if (session.LastKeys is { } last && last.Identity == target?.Identity && last.Chord with { Count = 1 } == chord
            && last.Chord.Count < KeyChordParser.MaxCount && session.Last()?.Id == last.StepId)
        {
            var merged = last.Chord with { Count = last.Chord.Count + 1 };
            session.LastKeys = last with { Chord = merged };
            UpdateStep(session, last.StepId, s => s with { Keys = merged.ToString() });
            return;
        }

        var added = AddStep(session, NewStep(RecordedStepKind.SendKeys, target) with { Keys = chord.ToString() }, target);
        session.LastKeys = added is null ? null : new LastKeys(added.Id, target?.Identity, chord);
        session.LastClick = null;
    }
}
