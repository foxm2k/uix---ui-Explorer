using System.Globalization;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;

namespace Uix.Daemon.Actions;

/// <summary>Physical input seen while a hardware action runs (real: <see cref="UserInputWatch"/>).</summary>
public interface IUserInputMonitor : IAsyncDisposable
{
    /// <summary>Physical inputs since the monitor started.</summary>
    int Count { get; }
}

/// <summary>
/// Windows facts and <c>SendInput</c> for hardware actions (real: <c>WindowsHardwarePlatform</c>; tests: a fake with a recording
/// injector, SPEC-PHASE4 §14). Coordinates are physical pixels.
/// </summary>
public interface IHardwarePlatform
{
    bool IsDesktopLocked();

    int ForegroundProcessId();

    /// <summary><c>SetForegroundWindow</c> and whether the window is in front afterwards (normally not from the background, probe P1).</summary>
    bool TrySetForeground(long topLevelWindow);

    ActionPoint CursorPosition();

    /// <summary>The user holds Ctrl, Shift, Alt or Win right now.</summary>
    bool UserHoldsModifier();

    /// <summary>Starts watching physical input (low-level hooks for the duration of one action).</summary>
    Task<IUserInputMonitor> WatchAsync();

    /// <summary>One <c>SendInput</c> call on the input thread <c>Uix.Input</c>.</summary>
    /// <returns>How many events were inserted.</returns>
    Task<int> InjectAsync(IReadOnlyList<NativeInput> batch);
}

/// <summary>
/// Hardware input (SPEC-PHASE4 §5.9): clicks, Unicode typing and key chords per <c>SendInput</c>. Daemon-wide serialized (one mouse,
/// one keyboard). Immediately before every batch it checks foreground, hit test and stability; physical input aborts
/// (<c>userInput</c>); every pressed key is released, also on failures (CLAUDE.md invariant 20); the cursor goes back where it was.
/// Keyboard actions bring the window to the front only in clean ways (D1): already in front → <c>SetForegroundWindow</c> → a click
/// into an editable target → a click on verified dead caption area → <c>foregroundDenied</c>.
/// </summary>
public sealed class HardwareExecutor : IActionExecutor
{
    public const string ForegroundChanged = "ForegroundChanged";
    public const string VerifyMismatch = "VerifyMismatch";

    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly IHardwarePlatform _hardware;
    private readonly IActionPlatform _platform;
    private readonly IReadOnlyDictionary<string, IActionableDriver> _drivers;
    private readonly Func<string, IActionTargetControl?> _controls;
    private readonly ActionPolicy _policy;
    private readonly IDaemonLog _log;
    private readonly Func<bool> _pickerActive;

    public HardwareExecutor(
        IHardwarePlatform hardware, IActionPlatform platform, IEnumerable<IActionableDriver> drivers, Func<string, IActionTargetControl?> controls,
        ActionPolicy policy, IDaemonLog log, Func<bool>? pickerActive = null)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _drivers = (drivers ?? throw new ArgumentNullException(nameof(drivers))).ToDictionary(d => d.Tech, StringComparer.OrdinalIgnoreCase);
        _controls = controls ?? throw new ArgumentNullException(nameof(controls));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _pickerActive = pickerActive ?? (() => false);
    }

    /// <summary>Two rectangles at least this far apart decide stability right before the batch.</summary>
    public TimeSpan StableInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// How long injected input may take to be processed (<c>SendInput</c> returns before the target handled it): the foreground after
    /// a click and the field content after typing are polled up to this long.
    /// </summary>
    public TimeSpan SettleTimeout { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Time limit of one read after input was sent (verification); never the request's cancellation.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(request);
        if (!_drivers.TryGetValue(node.Tech, out var driver))
        {
            throw new ActionNotActionableException("unsupported", $"Hardware input on '{node.Tech}' elements is not available.", TimeSpan.Zero, 1);
        }

        // One mouse, one keyboard: actions of all clients run one after the other. Waiting here dispatches nothing.
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var run = new Run(this, driver, _controls(node.Tech), node, request, cancellationToken);
            return await run.ExecuteAsync().ConfigureAwait(false);
        }
        finally
        {
            _serial.Release();
        }
    }

    /// <summary>State of one hardware action.</summary>
    private sealed class Run(HardwareExecutor owner, IActionableDriver driver, IActionTargetControl? control, INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        private readonly List<string> _warnings = [];
        private IUserInputMonitor? _monitor;
        private int _baseline;
        private ActionPoint? _cursor;
        private bool _changed;
        private string? _activation;
        private int _targetProcess;
        private bool _userInterfered;

        private IHardwarePlatform Hardware => owner._hardware;

        public async Task<ActionExecution> ExecuteAsync()
        {
            CheckPreconditions();
            var state = await ReadAsync().ConfigureAwait(false);
            _targetProcess = state.TopLevelWindow != 0 && owner._platform.ProcessOfWindow(state.TopLevelWindow) is var top and not 0 ? top : state.ProcessId;
            CheckIntegrity(state);

            // Not in view yet (the waiter reported needsScroll): scroll, then the checks below see the new rectangle.
            if (!ActionabilityRules.IsVisible(state, owner._platform.VirtualScreen) && state.CanScrollIntoView && control is not null &&
                await control.ScrollIntoViewAsync(node, cancellationToken).ConfigureAwait(false))
            {
                state = await ReadAsync().ConfigureAwait(false);
            }

            _monitor = await Hardware.WatchAsync().ConfigureAwait(false);
            _baseline = _monitor.Count;
            try
            {
                bool? verified = request.Kind switch
                {
                    ActionKind.Type => await TypeAsync(state).ConfigureAwait(false),
                    ActionKind.SendKeys => await SendKeysAsync(state).ConfigureAwait(false),
                    _ => await ClickTargetAsync(state).ConfigureAwait(false),
                };
                return new ActionExecution(Verified: verified, Warnings: _warnings, Activation: _activation);
            }
            catch (ActionFailedException ex) when (_activation is not null && ex.Activation is null)
            {
                throw new ActionFailedException(ex.Reason, ex.Message, ex.Partial, ex.InnerException) { Activation = _activation };
            }
            catch (Exception ex) when (_changed && ex is not ActionFailedException)
            {
                // Input was already sent: never a plain "cancelled"/timeout/stale – the caller must know the target may have changed.
                var reason = ex is OperationCanceledException ? "cancelled" : "driverError";
                throw new ActionFailedException(reason, $"The action stopped after part of its input was sent ({ex.GetType().Name}).", partial: true, ex)
                {
                    Activation = _activation,
                };
            }
            finally
            {
                // After physical input the mouse belongs to the user again: no restore that would pull it away.
                if (!_userInterfered)
                {
                    await RestoreCursorAsync().ConfigureAwait(false);
                }

                await _monitor.DisposeAsync().ConfigureAwait(false);
            }
        }

        private void CheckPreconditions()
        {
            if (owner._pickerActive())
            {
                throw new ActionFailedException("pickerActive", "A pick is running; hardware actions wait until it ends (PickerBusy).");
            }

            if (Hardware.IsDesktopLocked())
            {
                throw new ActionFailedException("desktopLocked", "The session is locked or a secure desktop (UAC, sign-in) is active; hardware input is impossible.");
            }
        }

        /// <summary>UIPI: <c>SendInput</c> into a higher-integrity window fails silently (SPEC-PHASE4 §5.9), so check before.</summary>
        private void CheckIntegrity(ActionTargetState state)
        {
            var daemon = owner._platform.DaemonIntegrity;
            foreach (var pid in new[] { state.ProcessId, _targetProcess }.Distinct())
            {
                if (owner._platform.DescribeProcess(pid) is not { IntegrityLevel: { } level } || level > daemon)
                {
                    throw new ElementAccessDeniedException(
                        "The target runs with higher privileges than the Uix daemon (UIPI); hardware input would be dropped silently.");
                }
            }
        }

        private async Task<bool?> ClickTargetAsync(ActionTargetState state)
        {
            var point = await CheckedClickPointAsync(state, request.Offset).ConfigureAwait(false);
            await ClickAsync(point, Button(request.Button), request.ClickCount, Modifiers(request.Modifiers)).ConfigureAwait(false);
            if (!await TargetInFrontAsync().ConfigureAwait(false))
            {
                _warnings.Add(ForegroundChanged);
                owner._log.Warn($"hardware click: the target process (pid {_targetProcess}) is not in the foreground after the click");
            }

            return null;
        }

        private async Task<bool?> TypeAsync(ActionTargetState state)
        {
            var text = request.Text!;
            var secret = state.IsSensitive || request.Sensitive;
            var clicked = await ActivateAsync(state, editable: true).ConfigureAwait(false);
            await FocusAsync(state, clicked).ConfigureAwait(false);

            string? before = null;
            if (!request.Replace && !secret && control is not null)
            {
                before = await ReadValueAsync().ConfigureAwait(false);
            }

            if (request.Replace)
            {
                await KeysAsync(InputBatches.Chord(KeyboardMap.KeyOf("A"), InputModifiers.Ctrl)).ConfigureAwait(false);
                await KeysAsync(InputBatches.Chord(KeyboardMap.KeyOf("Delete"), InputModifiers.None)).ConfigureAwait(false);
                if (!secret && control is not null && await SettledValueAsync(v => v.Length == 0).ConfigureAwait(false) is { Length: > 0 })
                {
                    throw new ActionFailedException("driverError", "Ctrl+A and Delete did not empty the field; nothing was typed.", partial: true);
                }
            }
            else
            {
                await KeysAsync(InputBatches.Chord(KeyboardMap.KeyOf("End"), InputModifiers.Ctrl)).ConfigureAwait(false);
            }

            foreach (var chunk in InputBatches.TextChunks(text))
            {
                await KeysAsync(InputBatches.Text(chunk)).ConfigureAwait(false);
            }

            if (secret || control is null || (!request.Replace && before is null))
            {
                return null;
            }

            var expected = Normalize(request.Replace ? text : (before ?? "") + text);
            var actual = await SettledValueAsync(v => string.Equals(Normalize(v), expected, StringComparison.Ordinal)).ConfigureAwait(false);
            if (actual is null)
            {
                return null;
            }

            var same = string.Equals(Normalize(actual), expected, StringComparison.Ordinal);
            if (!same)
            {
                _warnings.Add(VerifyMismatch);
            }

            return same;
        }

        private async Task<bool?> SendKeysAsync(ActionTargetState state)
        {
            var clicked = await ActivateAsync(state, editable: state.IsEditable).ConfigureAwait(false);
            await FocusAsync(state, clicked).ConfigureAwait(false);
            foreach (var chord in request.Keys!.Chords)
            {
                await KeysAsync(InputBatches.Chord(KeyboardMap.KeyOf(chord.Key), Modifiers(chord.Modifiers), chord.Count)).ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>D1 (SPEC-PHASE4 §5.9). Returns whether the activation clicked into the target itself (caret set, focus there).</summary>
        private async Task<bool> ActivateAsync(ActionTargetState state, bool editable)
        {
            if (Hardware.ForegroundProcessId() == _targetProcess)
            {
                return false;
            }

            if (Hardware.TrySetForeground(state.TopLevelWindow) && Hardware.ForegroundProcessId() == _targetProcess)
            {
                _activation = "setForeground";
                return false;
            }

            var screen = owner._platform.VirtualScreen;
            if (editable && ActionabilityRules.IsVisible(state, screen) && state.Bounds is { } bounds &&
                ActionabilityRules.ClickPoint(bounds, null) is { } inside &&
                await driver.ReceivesEventsAsync(node, state, inside, ActionMode.Hardware, cancellationToken).ConfigureAwait(false))
            {
                // Like every pointer batch: stable, visible and reachable right before the click (invariant 20).
                var point = await CheckedClickPointAsync(state, null).ConfigureAwait(false);
                await ClickAsync(point, MouseButtonKind.Left, 1, InputModifiers.None).ConfigureAwait(false);
                _activation = "click";
                return await TargetInFrontAsync().ConfigureAwait(false) ? true : throw Denied();
            }

            // The caption points are computed now (fresh rectangle, HTCAPTION and UIA hit test at this moment).
            var dead = control is null || state.TopLevelWindow == 0
                ? []
                : await control.DeadCaptionPointsAsync(state.TopLevelWindow, cancellationToken).ConfigureAwait(false);
            if (dead.Count > 0)
            {
                await ClickAsync(dead[0], MouseButtonKind.Left, 1, InputModifiers.None).ConfigureAwait(false);
                _activation = "titleBar";
                return await TargetInFrontAsync().ConfigureAwait(false) ? false : throw Denied();
            }

            throw Denied();
        }

        private async Task FocusAsync(ActionTargetState state, bool clickedIntoTarget)
        {
            if (clickedIntoTarget || state.HasFocus is true)
            {
                return;
            }

            // Keyboard focus inside the (now foreground) window; the keys go to the focused element.
            if (control is null || !await control.FocusAsync(node, cancellationToken).ConfigureAwait(false))
            {
                throw new ActionFailedException("driverError", "The element could not be focused for keyboard input.", _changed);
            }
        }

        private ActionFailedException Denied() => new(
            "foregroundDenied",
            "The target window is not in the foreground and could not be brought there without a risky click; bring the window to the front or use mode: semantic.",
            _changed);

        /// <summary>Right before a pointer batch: stable rectangle, click point inside, and the point reaches the element.</summary>
        private async Task<ActionPoint> CheckedClickPointAsync(ActionTargetState state, ActionPoint? offset)
        {
            await Task.Delay(owner.StableInterval, cancellationToken).ConfigureAwait(false);
            var again = await ReadAsync().ConfigureAwait(false);
            if (again.Bounds != state.Bounds || again.Bounds is not { IsEmpty: false } bounds)
            {
                throw new ActionNotActionableException("notStable", "The element moved right before the click; nothing was clicked.", TimeSpan.Zero, 1);
            }

            if (!ActionabilityRules.IsVisible(again, owner._platform.VirtualScreen))
            {
                throw new ActionNotActionableException("notVisible", "The element is not visible; nothing was clicked.", TimeSpan.Zero, 1);
            }

            var point = ActionabilityRules.ClickPoint(bounds, offset)
                ?? throw new ActionNotActionableException("unsupported", "The offset lies outside the element.", TimeSpan.Zero, 1);
            if (!await driver.ReceivesEventsAsync(node, again, point, ActionMode.Hardware, cancellationToken).ConfigureAwait(false))
            {
                throw new ActionNotActionableException("occluded", "Another element or window covers the click point; nothing was clicked.", TimeSpan.Zero, 1);
            }

            return point;
        }

        private async Task ClickAsync(ActionPoint point, MouseButtonKind button, int clicks, InputModifiers modifiers)
        {
            _cursor ??= Hardware.CursorPosition();
            var sent = Environment.TickCount;
            await InjectAsync(InputBatches.Click(new ScreenPoint(point.X, point.Y), button, clicks, modifiers, Screen())).ConfigureAwait(false);

            // Ticks on the GetTickCount basis, like the message time the target sees (diagnosis of lost injected input).
            owner._log.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"hardware click: {button} x{clicks} [{modifiers}] at {point.X},{point.Y} (target pid {_targetProcess}), batch sent at tick {sent}..{Environment.TickCount}"));
            if (!await SettleAsync(() => Hardware.CursorPosition() == point).ConfigureAwait(false))
            {
                var landed = Hardware.CursorPosition();
                owner._log.Warn($"hardware click: cursor at {landed.X},{landed.Y} after the batch, expected {point.X},{point.Y}");
            }
        }

        /// <summary>The target's process is (or becomes within <see cref="SettleTimeout"/>) the foreground process.</summary>
        private Task<bool> TargetInFrontAsync() => SettleAsync(() => Hardware.ForegroundProcessId() == _targetProcess);

        private async Task<bool> SettleAsync(Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + (long)owner.SettleTimeout.TotalMilliseconds;
            while (!condition())
            {
                if (Environment.TickCount64 >= deadline)
                {
                    return false;
                }

                await Task.Delay(20, CancellationToken.None).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>Reads the value after input was sent: with its own time limit, not the request's cancellation.</summary>
        private async Task<string?> ReadValueAsync()
        {
            using var limit = new CancellationTokenSource(owner.ReadTimeout);
            try
            {
                return await control!.ReadValueAsync(node, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ElementStaleException)
            {
                return null; // not readable now: the step is not verified, the input stands
            }
        }

        /// <summary>
        /// Polls the value until <paramref name="done"/> or <see cref="SettleTimeout"/>: injected keys reach the target through its input
        /// queue, a UIA read is a sent message and can overtake them.
        /// </summary>
        private async Task<string?> SettledValueAsync(Func<string, bool> done)
        {
            var deadline = Environment.TickCount64 + (long)owner.SettleTimeout.TotalMilliseconds;
            while (true)
            {
                var value = await ReadValueAsync().ConfigureAwait(false);
                if (value is null || done(value) || Environment.TickCount64 >= deadline)
                {
                    return value;
                }

                await Task.Delay(20, CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>A keyboard batch; before it the target window must still be in front (no keys into another app).</summary>
        private async Task KeysAsync(IReadOnlyList<NativeInput> batch)
        {
            if (Hardware.ForegroundProcessId() != _targetProcess)
            {
                throw new ActionFailedException("foregroundDenied", "The target window lost the foreground; the remaining keys were not sent.", _changed);
            }

            await InjectAsync(batch).ConfigureAwait(false);
        }

        /// <summary>
        /// One batch: checks cancellation, the picker and physical input right before it, injects it, and releases whatever a partly
        /// blocked batch left pressed.
        /// </summary>
        private async Task InjectAsync(IReadOnlyList<NativeInput> batch)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                if (!_changed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                throw new ActionFailedException("cancelled", "The request was cancelled; the remaining input was not sent.", partial: true);
            }

            if (owner._pickerActive())
            {
                throw new ActionFailedException("pickerActive", "A pick started; the remaining input was not sent.", _changed);
            }

            // A modifier the user holds would combine with the input (SPEC-PHASE4 §5.4); checked before the first batch only, because the
            // asynchronous key state may still show this action's own released modifiers for a moment. Later input is the hook's job.
            if (_monitor!.Count != _baseline || (!_changed && Hardware.UserHoldsModifier()))
            {
                _userInterfered = true;
                throw new ActionFailedException("userInput", "Physical keyboard or mouse input during the action; the remaining input was not sent.", _changed);
            }

            var inserted = 0;
            try
            {
                inserted = await Hardware.InjectAsync(batch).ConfigureAwait(false);
            }
            catch
            {
                // Unknown how much went in: release everything the batch could have left pressed (releasing an unpressed key is harmless).
                _changed = true;
                var lastPress = -1;
                for (var i = 0; i < batch.Count; i++)
                {
                    if (batch[i].Type == NativeInputType.Mouse
                        ? (batch[i].MouseFlags & (NativeMouseFlags.LeftDown | NativeMouseFlags.RightDown | NativeMouseFlags.MiddleDown)) != 0
                        : !batch[i].IsKeyUp)
                    {
                        lastPress = i;
                    }
                }

                if (InputBatches.ReleasesAfter(batch, lastPress + 1) is { Count: > 0 } all)
                {
                    await Hardware.InjectAsync(all).ConfigureAwait(false);
                }

                throw;
            }
            finally
            {
                _changed |= inserted > 0;
                if (inserted > 0 && inserted < batch.Count && InputBatches.ReleasesAfter(batch, inserted) is { Count: > 0 } releases)
                {
                    // Invariant 20: a key or button pressed by a partly inserted batch is released again.
                    await Hardware.InjectAsync(releases).ConfigureAwait(false);
                }
            }

            if (inserted < batch.Count)
            {
                throw new ActionFailedException("driverError", "Windows did not accept all input (another desktop or a higher-privileged window).", _changed);
            }
        }

        private async Task RestoreCursorAsync()
        {
            if (_cursor is not { } cursor || !owner._policy.RestoreCursor || Hardware.CursorPosition() == cursor)
            {
                return;
            }

            try
            {
                // Injected like the click itself (not SetCursorPos), so hooks never see it as physical input.
                var sent = Environment.TickCount;
                await Hardware.InjectAsync([InputBatches.MoveTo(new ScreenPoint(cursor.X, cursor.Y), Screen())]).ConfigureAwait(false);
                owner._log.Info(string.Create(CultureInfo.InvariantCulture, $"hardware action: cursor restored to {cursor.X},{cursor.Y} at tick {sent}"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                owner._log.Warn($"hardware action: could not restore the cursor: {ex.Message}");
            }
        }

        private async Task<ActionTargetState> ReadAsync() => await driver.ReadStateAsync(node, request, cancellationToken).ConfigureAwait(false);

        private ScreenRect Screen()
        {
            var screen = owner._platform.VirtualScreen;
            return new ScreenRect(screen.X, screen.Y, screen.Width, screen.Height);
        }

        private static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        private static MouseButtonKind Button(ClickButton button) => button switch
        {
            ClickButton.Right => MouseButtonKind.Right,
            ClickButton.Middle => MouseButtonKind.Middle,
            _ => MouseButtonKind.Left,
        };

        private static InputModifiers Modifiers(KeyModifiers modifiers) => (InputModifiers)(int)modifiers;
    }
}
