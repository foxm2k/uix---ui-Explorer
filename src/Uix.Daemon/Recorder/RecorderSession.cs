using System.Text;
using System.Threading.Channels;
using Uix.Core.Actions;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Recorder;

/// <summary>A recorded target: the element as registered at the time, its identity and its ancestor chain (saved right away, §6.3).</summary>
internal sealed record RecTarget(NodeSummary Node, string Identity, Task<IReadOnlyList<NodeSummary>> Path);

/// <summary>The latest element under the cursor (hover tracking, latest wins).</summary>
internal sealed record HoverHit(RecTarget Target, int X, int Y, long TimeMs);

/// <summary>A button that went down and waits for its release.</summary>
internal sealed record PendingClick(RecorderMouseButton Button, int X, int Y, long TimeMs, RecTarget? Target, KeyModifiers Modifiers, bool Ignored);

/// <summary>The last click step (a second click on the same target within the double-click limits turns it into a double click).</summary>
internal sealed record LastClick(int StepId, string Identity, int X, int Y, long TimeMs);

/// <summary>The last <c>sendKeys</c> step (an identical chord on the same target right after it raises its count).</summary>
internal sealed record LastKeys(int StepId, string? Identity, KeyChord Chord);

/// <summary>How the text of a field is recorded.</summary>
internal enum FieldMode
{
    /// <summary>Not known yet (classification or the value probe is running).</summary>
    Unknown,

    /// <summary>From the field's value when the focus leaves it (D14, the normal case).</summary>
    Value,

    /// <summary>The field has no readable value and is not sensitive: keys are translated (<c>ToUnicodeEx</c> fallback).</summary>
    Translate,

    /// <summary>No text at all (sensitive, protected, unknown or not a field).</summary>
    Redacted,
}

/// <summary>
/// The field the user is typing into. Holds only a key count and, for <see cref="FieldMode.Translate"/>, the translated text; never
/// a character before the field was classified as not sensitive (SPEC-PHASE5 §6.2). <see cref="ToString"/> never shows text.
/// </summary>
internal sealed class FieldContext(RecTarget? target, Task<TargetClass> classification)
{
    private readonly Lock _gate = new();
    private FieldSample? _sample;

    public RecTarget? Target { get; } = target;

    public Task<TargetClass> Classification { get; } = classification;

    /// <summary>Set once the mode is decided (on the event loop).</summary>
    public FieldMode Mode { get; set; } = FieldMode.Unknown;

    /// <summary>Decides the mode in the background (classification, then a value probe).</summary>
    public Task<FieldMode>? ModeProbe { get; set; }

    /// <summary>Keys that changed the field (printable or editing).</summary>
    public int Keys { get; set; }

    /// <summary>Keys that could not be translated (before the mode was known, editing keys in the fallback).</summary>
    public bool Incomplete { get; set; }

    /// <summary>Translated text (<see cref="FieldMode.Translate"/> only).</summary>
    public StringBuilder Buffer { get; } = new();

    public DeadKeyComposer Composer { get; } = new();

    /// <summary>Cancels the pending value sample.</summary>
    public CancellationTokenSource? SampleCts { get; set; }

    /// <summary>The last key was Backspace or Delete (an empty final value is then the user's own clearing, not a missed read).</summary>
    public bool LastKeyDeleted { get; set; }

    /// <summary>
    /// The last sampled value (while typing, 150 ms after the last key) with the key count at that time: used when the final read
    /// fails or finds the field emptied by the application (e.g. cleared on submit).
    /// </summary>
    public FieldSample? Sample
    {
        get
        {
            lock (_gate)
            {
                return _sample;
            }
        }

        set
        {
            lock (_gate)
            {
                _sample = value;
            }
        }
    }

    public override string ToString() => $"field {Target?.Node.ElementId ?? "-"} mode={Mode} keys={Keys}";
}

/// <summary>A sampled field value and the number of keys typed into the field when it was read.</summary>
internal sealed record FieldSample(string Value, int Keys)
{
    public override string ToString() => $"sample ({Value.Length} chars, {Keys} keys)";
}

/// <summary>One installation of the input hooks (start or resume) and its loops.</summary>
internal sealed class InputRun(IRecorderInput input)
{
    public IRecorderInput Input { get; } = input;

    public CancellationTokenSource Cts { get; } = new();

    public Task Loops { get; set; } = Task.CompletedTask;
}

/// <summary>State of one recording. Event state is only touched on the event loop; steps and notifications are thread-safe.</summary>
internal sealed class RecorderSession(IRecorderClient owner, string? preferTech)
{
    private readonly Lock _steps = new();
    private readonly List<RecordedStep> _list = [];
    private int _nextId;

    public IRecorderClient Owner { get; } = owner;

    public string? PreferTech { get; } = preferTech;

    /// <summary>Lifetime of the whole recording (generator, notifications, final flush).</summary>
    public CancellationTokenSource Life { get; } = new();

    /// <summary>Serialises pause, resume and stop.</summary>
    public SemaphoreSlim Transitions { get; } = new(1, 1);

    public TaskCompletionSource<IReadOnlyList<RecordedStep>> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Finishing { get; set; }

    /// <summary>1 once the recording released the picker/action exclusion (<c>RecorderService.ReleaseExclusion</c>).</summary>
    public int ExclusionReleased;

    public bool Paused { get; set; }

    public InputRun? Run { get; set; }

    public Channel<Func<IRecorderClient, Task>> Notifications { get; } =
        Channel.CreateUnbounded<Func<IRecorderClient, Task>>(new UnboundedChannelOptions { SingleReader = true });

    public Task NotifyLoop { get; set; } = Task.CompletedTask;

    public Channel<(int StepId, RecTarget Target)> Generate { get; } =
        Channel.CreateUnbounded<(int, RecTarget)>(new UnboundedChannelOptions { SingleReader = true });

    public Task GenerateLoop { get; set; } = Task.CompletedTask;

    // ---- event-loop state ----
    private HoverHit? _hover;

    public HoverHit? Hover
    {
        get => Volatile.Read(ref _hover);
        set => Volatile.Write(ref _hover, value);
    }

    public KeyModifiers Held { get; set; }

    public bool ShiftDown { get; set; }

    public bool CtrlDown { get; set; }

    public bool AltDown { get; set; }

    public bool WinDown { get; set; }

    public bool CapsLock { get; set; }

    public PendingClick? Pending { get; set; }

    public LastClick? LastClick { get; set; }

    public LastKeys? LastKeys { get; set; }

    /// <summary>The last clicked target: typing right after a click goes into it when it is a field.</summary>
    public RecTarget? LastClickTarget { get; set; }

    /// <summary>
    /// <see cref="LastClickTarget"/> comes from a click or a focus query (keys go there without asking again); <c>false</c> after a
    /// field ended by a named key (Enter, Tab, …): the application may have moved the focus, so the focus decides.
    /// </summary>
    public bool ClickTargetConfirmed { get; set; }

    /// <summary>
    /// Top-level window the current input context belongs to (the window of the last recorded click, else the foreground window of
    /// the last key); 0 = not known. Keys arriving in another foreground window end the field and the click context.
    /// </summary>
    public nint InputWindow { get; set; }

    /// <summary>Forgets where input went (pause, resume, ignored chords such as Alt+Tab, a switch to another window).</summary>
    public void ResetInputContext()
    {
        LastClickTarget = null;
        LastClick = null;
        LastKeys = null;
        Pending = null;
        InputWindow = 0;
        Hover = null;
    }

    public FieldContext? Field { get; set; }

    /// <summary>Classifications by identity, started at the click or focus change (SPEC-PHASE5 §6.4).</summary>
    public Dictionary<string, Task<TargetClass>> Classes { get; } = new(StringComparer.Ordinal);

    public bool LimitReported { get; set; }

    /// <summary>
    /// Adds a step with the next id; <c>null</c> once the step limit is reached. <paramref name="queued"/> runs inside the lock, so
    /// notifications are queued in the order the steps changed (the queue is unbounded and never blocks).
    /// </summary>
    public RecordedStep? Add(RecordedStep step, int limit, Action<RecordedStep> queued)
    {
        lock (_steps)
        {
            if (_list.Count >= limit)
            {
                return null;
            }

            step = step with { Id = ++_nextId };
            _list.Add(step);
            queued(step);
            return step;
        }
    }

    /// <summary>Changes a step; <paramref name="queued"/> runs inside the lock (see <see cref="Add"/>).</summary>
    public RecordedStep? Update(int id, Func<RecordedStep, RecordedStep> change, Action<RecordedStep> queued)
    {
        lock (_steps)
        {
            var index = _list.FindIndex(s => s.Id == id);
            if (index < 0)
            {
                return null;
            }

            var updated = change(_list[index]);
            _list[index] = updated;
            queued(updated);
            return updated;
        }
    }

    public RecordedStep? Last()
    {
        lock (_steps)
        {
            return _list.Count == 0 ? null : _list[^1];
        }
    }

    public IReadOnlyList<RecordedStep> Snapshot()
    {
        lock (_steps)
        {
            return [.. _list];
        }
    }
}
