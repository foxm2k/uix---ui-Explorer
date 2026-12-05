using Uix.Daemon.Picker;

namespace Uix.Daemon.Recorder;

/// <summary>
/// Mutual exclusion of the input users (SPEC-PHASE5 §6.1, D13): a recording excludes picks and executed actions (and vice versa);
/// dry runs are never affected. Picks and actions keep their Phase-4 relation (only hardware input is refused during a pick,
/// <see cref="Actions.ActionService"/>). Conflicts are <see cref="PickerBusyException"/> (-32005) with the reason.
/// </summary>
public sealed class InputExclusion
{
    private readonly Lock _gate = new();
    private bool _picker;
    private bool _recorder;
    private int _actions;

    /// <summary>Audit reason of a conflict with a recording.</summary>
    public const string RecorderActive = "recorderActive";

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _recorder;
            }
        }
    }

    /// <exception cref="PickerBusyException">A recording is running.</exception>
    public void EnterPicker()
    {
        lock (_gate)
        {
            if (_recorder)
            {
                throw new PickerBusyException("A recording is running; picking is not possible until it stops.", RecorderActive);
            }

            _picker = true;
        }
    }

    public void ExitPicker()
    {
        lock (_gate)
        {
            _picker = false;
        }
    }

    /// <exception cref="PickerBusyException">A pick or an executed action is running.</exception>
    public void EnterRecorder()
    {
        lock (_gate)
        {
            if (_recorder)
            {
                throw new PickerBusyException("A recording is already running.");
            }

            if (_picker)
            {
                throw new PickerBusyException("A pick is running; recording is not possible until it ends.");
            }

            if (_actions > 0)
            {
                throw new PickerBusyException("An action is being executed; recording is not possible until it ends.");
            }

            _recorder = true;
        }
    }

    public void ExitRecorder()
    {
        lock (_gate)
        {
            _recorder = false;
        }
    }

    /// <summary>Marks an executed (not dry-run) action as running until the returned scope is disposed.</summary>
    /// <exception cref="PickerBusyException">A recording is running.</exception>
    public IDisposable EnterAction()
    {
        lock (_gate)
        {
            if (_recorder)
            {
                throw new PickerBusyException("A recording is running; actions are not executed until it stops (dryRun is possible).", RecorderActive);
            }

            _actions++;
        }

        return new ActionScope(this);
    }

    private void ExitAction()
    {
        lock (_gate)
        {
            _actions--;
        }
    }

    private sealed class ActionScope(InputExclusion owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ExitAction();
            }
        }
    }
}
