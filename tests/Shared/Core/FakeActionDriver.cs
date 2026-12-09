using System.Collections.Concurrent;
using Uix.Core.Actions;
using Uix.Core.Drivers;

namespace Uix.Tests.Shared;

/// <summary>Mutable actionability of one <see cref="FakeNode"/> (SPEC-PHASE4 §14): tests change it while the waiter polls.</summary>
public sealed class FakeActionState
{
    public bool Enabled { get; set; } = true;

    public bool? Editable { get; set; }

    public bool Sensitive { get; set; }

    /// <summary>A command line such as SAP's OK-code field (<see cref="ActionTargetState.IsCommandField"/>).</summary>
    public bool CommandField { get; set; }

    public bool Focusable { get; set; } = true;

    /// <summary>Semantic method for every request; <c>null</c> = by role (see <see cref="FakeActionDriver"/>).</summary>
    public string? SemanticMethod { get; set; }

    /// <summary>No semantic path at all (overrides <see cref="SemanticMethod"/>).</summary>
    public bool NoSemantic { get; set; }

    public bool SemanticMayBlock { get; set; }

    public bool SemanticTargetsPoint { get; set; }

    /// <summary><c>null</c> = by action kind (not for invoke/focus).</summary>
    public bool? HardwarePossible { get; set; }

    /// <summary>Something covers the element (the hit test fails).</summary>
    public bool Occluded { get; set; }

    public bool CanScrollIntoView { get; set; }

    public int ProcessId { get; set; } = 4242;

    public long TopLevelWindow { get; set; } = 0x1000;

    /// <summary>Thrown by the next state reads (e.g. <see cref="ElementStaleException"/>, <see cref="TimeoutException"/>).</summary>
    public Exception? Failure { get; set; }

    /// <summary>The field's value for <see cref="IActionableDriver.ReadValueAsync"/> (recorder, S27); <c>null</c> = no readable value.</summary>
    public string? Value { get; set; }
}

/// <summary>
/// <see cref="IActionableDriver"/> and <see cref="IActionExecutor"/> over a <see cref="FakeNode"/> tree (SPEC-PHASE4 §14). Bounds and
/// offscreen come from the node; everything else from a per-node <see cref="FakeActionState"/>. Executions are recorded – including
/// the text, which is exactly what a real driver would receive.
/// </summary>
public sealed class FakeActionDriver(string tech = "uia") : IActionableDriver, IActionExecutor
{
    private readonly ConcurrentDictionary<string, FakeActionState> _states = new();
    private int _reads;

    public string Tech { get; } = tech;

    public int ReadCount => Volatile.Read(ref _reads);

    public ConcurrentQueue<(INode Node, ActionRequest Request, ActionPlan Plan)> Executed { get; } = new();

    /// <summary>Result of the next executions (default: done, not verified).</summary>
    public ActionExecution Execution { get; set; } = new();

    /// <summary>Runs before every state read (e.g. advance a scenario, inject a delay).</summary>
    public Func<INode, CancellationToken, Task>? BeforeRead { get; set; }

    public FakeActionState State(INode node) => _states.GetOrAdd(node.Identity, _ => new FakeActionState());

    public FakeActionDriver Configure(INode node, Action<FakeActionState> configure)
    {
        configure(State(node));
        return this;
    }

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (BeforeRead is { } before)
        {
            await before(node, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var state = State(node);
        if (state.Failure is { } failure)
        {
            throw failure;
        }

        var textual = node.Role is "edit" or "document" or "combobox";
        var editable = state.Editable ?? textual;
        string? semantic = state.NoSemantic ? null : state.SemanticMethod ?? request.Kind switch
        {
            ActionKind.Click when request.IsPlainClick => "fake.invoke",
            ActionKind.Invoke => "fake.invoke",
            ActionKind.Type when editable => "fake.setValue",
            ActionKind.Select => "fake.select",
            ActionKind.Focus when state.Focusable => "fake.focus",
            _ => null,
        };
        var hardware = state.HardwarePossible ?? ActionPlanner.HardwareMethod(request.Kind) is not null;
        return new ActionTargetState
        {
            IsEnabled = state.Enabled,
            IsOffscreen = node.IsOffscreen,
            Bounds = node.Bounds,
            IsEditable = editable,
            IsSensitive = state.Sensitive,
            IsCommandField = state.CommandField,
            IsFocusable = state.Focusable,
            ProcessId = state.ProcessId,
            TopLevelWindow = state.TopLevelWindow,
            SemanticMethod = semantic,
            SemanticMayBlock = state.SemanticMayBlock,
            SemanticTargetsPoint = state.SemanticTargetsPoint,
            HardwarePossible = hardware,
            CanScrollIntoView = state.CanScrollIntoView,
        };
    }

    /// <summary>Value reads (a sensitive field is never read: it answers <see cref="FieldValue.Secret"/> without counting).</summary>
    public int ValueReads => Volatile.Read(ref _valueReads);

    private int _valueReads;

    /// <summary>Runs before every value read (e.g. a slow final read while a recording stops).</summary>
    public Func<CancellationToken, Task>? BeforeValueRead { get; set; }

    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        if (BeforeValueRead is { } before)
        {
            await before(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var state = State(node);
        if (state.Failure is { } failure)
        {
            throw failure;
        }

        if (state.Sensitive)
        {
            return FieldValue.Secret;
        }

        Interlocked.Increment(ref _valueReads);
        return state.Value is { } value ? FieldValue.Of(value) : FieldValue.Unsupported;
    }

    public ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken) =>
        ValueTask.FromResult(!State(node).Occluded && node.Bounds is { } b && point.X >= b.Left && point.X < b.Right && point.Y >= b.Top && point.Y < b.Bottom);

    /// <summary>Runs inside every execution before it is recorded (e.g. hold an action "in progress").</summary>
    public Func<CancellationToken, Task>? BeforeExecute { get; set; }

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        if (BeforeExecute is { } before)
        {
            await before(cancellationToken);
        }

        Executed.Enqueue((node, request, plan));
        return Execution;
    }
}

/// <summary>
/// Virtual time for the waiter: <see cref="DelayAsync"/> advances <see cref="Elapsed"/> at once and then runs
/// <see cref="OnAdvance"/>, so a test scripts "enabled after 300 ms" deterministically.
/// </summary>
public sealed class ManualActionClock : IActionClock
{
    private readonly Lock _gate = new();
    private TimeSpan _elapsed;

    public TimeSpan Elapsed
    {
        get
        {
            lock (_gate)
            {
                return _elapsed;
            }
        }
    }

    public List<TimeSpan> Delays { get; } = [];

    /// <summary>Runs after every delay with the new time.</summary>
    public Action<TimeSpan>? OnAdvance { get; set; }

    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _elapsed += by;
        }
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan now;
        lock (_gate)
        {
            _elapsed += delay;
            Delays.Add(delay);
            now = _elapsed;
        }

        OnAdvance?.Invoke(now);
        return Task.CompletedTask;
    }
}
