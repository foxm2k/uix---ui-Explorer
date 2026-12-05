namespace Uix.Protocol.Dtos;

/// <summary>
/// Starts a recording for the calling connection (SPEC-PHASE5 §6, capability <c>recorder</c>). Its notifications
/// (<c>recorder.step</c>, <c>recorder.stepUpdated</c>, <c>recorder.state</c>) go only to this connection; when it ends, the
/// recording ends at once. Picker, recorder and executed actions exclude each other (<c>PickerBusy</c>).
/// </summary>
public sealed record RecorderStartParams
{
    /// <summary>Preferred driver of the hit tests (like <c>picker.start { tech }</c>); <c>null</c> = the router decides.</summary>
    public string? PreferTech { get; init; }
}

public sealed record RecorderStartResult;

/// <summary><c>recorder.pause</c>: removes the input hooks until <c>recorder.resume</c>.</summary>
public sealed record RecorderPauseParams;

/// <summary><c>recorder.resume</c>: installs the input hooks again.</summary>
public sealed record RecorderResumeParams;

/// <summary><c>recorder.stop</c>: ends the recording; the result holds every recorded step (the daemon keeps nothing).</summary>
public sealed record RecorderStopParams;

public sealed record RecorderStopResult
{
    public required IReadOnlyList<RecordedStep> Steps { get; init; }
}

public enum RecordedStepKind
{
    Click,
    DoubleClick,
    RightClick,

    /// <summary>The text of a field, read from its value when the focus left it (<see cref="RecordedStep.Text"/>).</summary>
    Type,

    /// <summary>Named keys and chords in the grammar of <c>action.sendKeys</c> (<see cref="RecordedStep.Keys"/>).</summary>
    SendKeys,
}

/// <summary>
/// One recorded step (SPEC-PHASE5 §6.5). The selector may follow later (<c>recorder.stepUpdated</c>); a <c>type</c> step of a
/// sensitive or unclassified field carries no text but <see cref="Redacted"/> (CLAUDE.md invariant 19).
/// </summary>
public sealed record RecordedStep
{
    /// <summary>1-based number within the recording; edited lists keep it as the step's identity.</summary>
    public required int Id { get; init; }

    public required RecordedStepKind Kind { get; init; }

    /// <summary>The target's selector; absent while it is being generated or if none could be built.</summary>
    public string? Selector { get; init; }

    /// <summary>The selector matched exactly this element when it was generated.</summary>
    public bool? Unique { get; init; }

    /// <summary>The element was gone before its selector was generated: the selector was built from the saved ancestors and not checked.</summary>
    public bool? Unverified { get; init; }

    /// <summary>Other selectors for the target (e.g. the UIA one when the CDP <c>attr.data-testid</c> selector was preferred).</summary>
    public IReadOnlyList<string>? Alternatives { get; init; }

    /// <summary>The target as registered while recording (valid while the daemon and the element live).</summary>
    public string? ElementId { get; init; }

    public NodeSummary? Target { get; init; }

    /// <summary><c>type</c>: the field's text (replaces its content). Never present for redacted steps.</summary>
    public string? Text { get; init; }

    /// <summary>
    /// <c>type</c>: <c>false</c> = append (text from the keystrokes of a field without a readable value); absent = replace the content.
    /// </summary>
    public bool? Replace { get; init; }

    /// <summary><c>type</c>: the text was not recorded (sensitive or protected target, or not classified in time).</summary>
    public bool? Redacted { get; init; }

    /// <summary>
    /// Why the text was not recorded: <c>sensitive</c>, <c>protectedProcess</c> (blocked or guarded process), <c>accessDenied</c>
    /// (higher integrity level than the daemon), <c>unclassified</c>.
    /// </summary>
    public string? RedactedReason { get; init; }

    /// <summary><c>type</c>: part of the input could not be recorded (keystrokes before the field was classified, editing keys).</summary>
    public bool? Incomplete { get; init; }

    /// <summary><c>sendKeys</c>: e.g. <c>Enter</c>, <c>Ctrl+S</c>, <c>Down*3</c>.</summary>
    public string? Keys { get; init; }

    /// <summary>Clicks: absent = left.</summary>
    public MouseButton? Button { get; init; }

    /// <summary>Clicks: held modifiers (<c>ctrl</c>, <c>shift</c>, <c>alt</c>).</summary>
    public IReadOnlyList<string>? Modifiers { get; init; }

    /// <summary>Clicks: the click point relative to the target's top-left corner, when it matters (absent = the centre).</summary>
    public Point? Offset { get; init; }

    /// <summary>Notes about the step (e.g. <c>SelectorNotUnique</c>, <c>DragNotRecorded</c>); empty if none.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>Never prints the recorded text (invariant 19), only its length.</summary>
    public override string ToString() =>
        $"RecordedStep {{ Id = {Id}, Kind = {Kind}, ElementId = {ElementId}, Selector = {Selector}, Text = <redacted {Text?.Length ?? 0} chars>, Redacted = {Redacted}, Keys = {Keys} }}";
}

/// <summary>A new step (only to the connection that started the recording).</summary>
public sealed record RecorderStepNotification
{
    public required RecordedStep Step { get; init; }
}

/// <summary>A step changed (its selector is ready, a click became a double click, …); replaces the step with the same id.</summary>
public sealed record RecorderStepUpdatedNotification
{
    public required RecordedStep Step { get; init; }
}

public enum RecorderState
{
    Recording,
    Paused,
    Stopped,
}

/// <summary>The recording's state changed.</summary>
public sealed record RecorderStateNotification
{
    public required RecorderState State { get; init; }

    /// <summary>With <see cref="RecorderState.Stopped"/>: <c>request</c>, <c>shutdown</c> or <c>error</c>.</summary>
    public string? Reason { get; init; }
}

public enum CodeLanguage
{
    /// <summary>Python with <c>uix-client</c>.</summary>
    Python,

    /// <summary>C# with <c>Uix.Client</c>.</summary>
    Csharp,

    /// <summary>A PowerShell script that calls <c>uix.exe</c>.</summary>
    Cli,
}

/// <summary>Turns (possibly edited) steps into code (SPEC-PHASE5 §6.6). Stateless; no recording is needed.</summary>
public sealed record CodeExportParams
{
    /// <summary>At most 2000 steps.</summary>
    public required IReadOnlyList<RecordedStep> Steps { get; init; }

    public required CodeLanguage Language { get; init; }

    /// <summary>Timeout of every action in the code (0–60000 ms); absent = the daemon's default.</summary>
    public int? TimeoutMs { get; init; }
}

public sealed record CodeExportResult
{
    public required string Code { get; init; }

    /// <summary>Steps that could not be exported as they are (e.g. without a selector), as <c>step N: …</c>.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}
