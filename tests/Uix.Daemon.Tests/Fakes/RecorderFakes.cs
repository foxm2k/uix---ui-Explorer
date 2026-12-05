using System.Collections.Concurrent;
using System.Threading.Channels;
using Uix.Daemon.Recorder;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests.Fakes;

/// <summary>Fake hooks: the test writes input events; hook installations and the badge are recorded (S27).</summary>
internal sealed class FakeRecorderPlatform : IRecorderPlatform
{
    private readonly Lock _gate = new();
    private long _time = 10_000;

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public FakeRecorderInput? Input { get; private set; }

    /// <summary>Whether hooks are installed right now.</summary>
    public bool HooksInstalled { get; private set; }

    /// <summary><c>null</c> = hidden, else paused or not.</summary>
    public bool? Badge { get; private set; }

    public ConcurrentQueue<string> BadgeHistory { get; } = new();

    /// <summary>Process of the top-level window at a point (blocked processes are ignored).</summary>
    public Func<int, int, int> RootProcess { get; set; } = (_, _) => AppPid;

    /// <summary>The fake app (FakeActionPlatform.AppPid).</summary>
    public const int AppPid = 4242;

    public (int TimeMs, int Width, int Height) DoubleClick { get; set; } = (500, 4, 4);

    public (int Width, int Height) DragThreshold { get; set; } = (4, 4);

    public bool CapsLockOn => false;

    /// <summary>Calls of <see cref="Translate"/> (a sensitive field must never get here).</summary>
    public int Translations => Volatile.Read(ref _translations);

    private int _translations;

    /// <summary>Holds hook installation until completed (tests of a disconnect while a recording starts).</summary>
    public TaskCompletionSource? StartGate { get; set; }

    /// <summary>Completes when <see cref="StartInputAsync"/> waits at <see cref="StartGate"/>.</summary>
    public TaskCompletionSource StartWaiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Thrown by the next hook installations (a failed start).</summary>
    public Exception? StartFailure { get; set; }

    public async Task<IRecorderInput> StartInputAsync()
    {
        if (StartFailure is { } failure)
        {
            throw failure;
        }

        if (StartGate is { } gate)
        {
            StartWaiting.TrySetResult();
            await gate.Task.ConfigureAwait(false);
        }

        lock (_gate)
        {
            StartCount++;
            HooksInstalled = true;
            Input = new FakeRecorderInput(this);
            return Input;
        }
    }

    /// <summary>The fake app's top-level window (what a click makes the input context).</summary>
    public const nint AppWindow = 0x1000;

    /// <summary>Top-level window at a point.</summary>
    public Func<int, int, nint> RootWindow { get; set; } = (_, _) => AppWindow;

    /// <summary>Foreground window reported with keys (0 = unknown, as before S27 review).</summary>
    public nint Foreground { get; set; }

    /// <summary>Process of a window (foreground checks of keys).</summary>
    public Func<nint, int> WindowProcess { get; set; } = _ => AppPid;

    public nint RootWindowAt(int x, int y) => RootWindow(x, y);

    public int ProcessOfWindow(nint window) => WindowProcess(window);

    internal void OnStopped()
    {
        lock (_gate)
        {
            StopCount++;
            HooksInstalled = false;
        }
    }

    public Task ShowBadgeAsync(bool paused)
    {
        Badge = paused;
        BadgeHistory.Enqueue(paused ? "paused" : "rec");
        return Task.CompletedTask;
    }

    public Task HideBadgeAsync()
    {
        Badge = null;
        BadgeHistory.Enqueue("hidden");
        return Task.CompletedTask;
    }

    public int RootProcessAt(int x, int y) => RootProcess(x, y);

    /// <summary>Letters and digits as a US layout would type them; <c>^</c> (VK_OEM_5 here) is a dead key.</summary>
    public TranslatedKey Translate(int virtualKey, int scanCode, TranslatorModifiers modifiers, nint keyboardLayout)
    {
        Interlocked.Increment(ref _translations);
        if (virtualKey == 0xDC)
        {
            return new TranslatedKey("^", Dead: true);
        }

        if (virtualKey is >= 'A' and <= 'Z')
        {
            var upper = modifiers.HasFlag(TranslatorModifiers.Shift) ^ modifiers.HasFlag(TranslatorModifiers.CapsLock);
            return new TranslatedKey(((char)(upper ? virtualKey : virtualKey + 32)).ToString(), false);
        }

        return virtualKey is >= '0' and <= '9' || virtualKey == ' ' ? new TranslatedKey(((char)virtualKey).ToString(), false) : TranslatedKey.None;
    }

    /// <summary>Next hook timestamp (advances by <paramref name="ms"/>).</summary>
    public long Tick(int ms = 50) => Interlocked.Add(ref _time, ms);

    public FakeRecorderInput Current => Input ?? throw new InvalidOperationException("No hooks installed.");

    // ---- scripting helpers ----

    public void Move(int x, int y, int afterMs = 20) => Current.WriteMove(new RecorderInputEvent(RecorderInputKind.Move, Tick(afterMs), x, y));

    public void Down(int x, int y, RecorderMouseButton button = RecorderMouseButton.Left, int afterMs = 50) =>
        Current.Write(new RecorderInputEvent(RecorderInputKind.MouseDown, Tick(afterMs), x, y, button));

    public void Up(int x, int y, RecorderMouseButton button = RecorderMouseButton.Left, int afterMs = 50) =>
        Current.Write(new RecorderInputEvent(RecorderInputKind.MouseUp, Tick(afterMs), x, y, button));

    public void Click(int x, int y, RecorderMouseButton button = RecorderMouseButton.Left, int afterMs = 50)
    {
        Down(x, y, button, afterMs);
        Up(x, y, button, 30);
    }

    public void KeyDown(int vk) =>
        Current.Write(new RecorderInputEvent(RecorderInputKind.KeyDown, Tick(30), VirtualKey: vk, ScanCode: vk, KeyboardLayout: 0x0409, ForegroundWindow: Foreground));

    public void KeyUp(int vk) => Current.Write(new RecorderInputEvent(RecorderInputKind.KeyUp, Tick(30), VirtualKey: vk, ScanCode: vk));

    public void Key(int vk)
    {
        KeyDown(vk);
        KeyUp(vk);
    }

    /// <summary>Types letters, digits and spaces key by key (upper case with Shift).</summary>
    public void Type(string text)
    {
        foreach (var c in text)
        {
            var upper = char.IsUpper(c);
            if (upper)
            {
                KeyDown(0xA0);
            }

            Key(char.ToUpperInvariant(c));
            if (upper)
            {
                KeyUp(0xA0);
            }
        }
    }

    public void Chord(int modifier, int vk)
    {
        KeyDown(modifier);
        Key(vk);
        KeyUp(modifier);
    }
}

internal sealed class FakeRecorderInput(FakeRecorderPlatform owner) : IRecorderInput
{
    private readonly Channel<RecorderInputEvent> _moves = Channel.CreateBounded<RecorderInputEvent>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<RecorderInputEvent> _events = Channel.CreateUnbounded<RecorderInputEvent>();

    public ChannelReader<RecorderInputEvent> Moves => _moves.Reader;

    public ChannelReader<RecorderInputEvent> Events => _events.Reader;

    public bool Stopped { get; private set; }

    public void Write(RecorderInputEvent e) => _events.Writer.TryWrite(e);

    public void WriteMove(RecorderInputEvent e) => _moves.Writer.TryWrite(e);

    public Task StopAsync()
    {
        if (!Stopped)
        {
            Stopped = true;
            _moves.Writer.TryComplete();
            _events.Writer.TryComplete();
            owner.OnStopped();
        }

        return Task.CompletedTask;
    }
}

/// <summary>Collects the recorder's notifications in order; can fail its sends (owner unreachable).</summary>
internal sealed class FakeRecorderClient(int id) : IRecorderClient
{
    private readonly Lock _gate = new();
    private readonly List<object> _all = [];

    public int Id { get; } = id;

    public bool Fail { get; set; }

    public IReadOnlyList<object> All
    {
        get
        {
            lock (_gate)
            {
                return [.. _all];
            }
        }
    }

    /// <summary>The current steps: every <c>recorder.step</c>, replaced by later <c>recorder.stepUpdated</c>.</summary>
    public IReadOnlyList<RecordedStep> Steps
    {
        get
        {
            var steps = new List<RecordedStep>();
            foreach (var item in All)
            {
                switch (item)
                {
                    case RecorderStepNotification added:
                        steps.Add(added.Step);
                        break;
                    case RecorderStepUpdatedNotification updated:
                        var index = steps.FindIndex(s => s.Id == updated.Step.Id);
                        if (index >= 0)
                        {
                            steps[index] = updated.Step;
                        }

                        break;
                }
            }

            return steps;
        }
    }

    public IReadOnlyList<RecorderState> States => All.OfType<RecorderStateNotification>().Select(s => s.State).ToArray();

    private Task Add(object item)
    {
        if (Fail)
        {
            throw new IOException("pipe broken");
        }

        lock (_gate)
        {
            _all.Add(item);
        }

        return Task.CompletedTask;
    }

    public Task NotifyStepAsync(RecordedStep step) => Add(new RecorderStepNotification { Step = step });

    public Task NotifyStepUpdatedAsync(RecordedStep step) => Add(new RecorderStepUpdatedNotification { Step = step });

    public Task NotifyStateAsync(RecorderStateNotification state) => Add(state);

    /// <summary>Waits until the steps satisfy <paramref name="condition"/>.</summary>
    public async Task<IReadOnlyList<RecordedStep>> WaitForStepsAsync(Func<IReadOnlyList<RecordedStep>, bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var steps = Steps;
            if (condition(steps))
            {
                return steps;
            }

            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException($"steps: {string.Join(" | ", steps.Select(Describe))}");
            }

            await Task.Delay(10);
        }
    }

    public static string Describe(RecordedStep s) =>
        $"{s.Id}:{s.Kind} sel={s.Selector ?? "-"} keys={s.Keys ?? "-"} redacted={s.Redacted} reason={s.RedactedReason ?? "-"} hasText={s.Text is not null} warn=[{string.Join(",", s.Warnings)}]";
}
