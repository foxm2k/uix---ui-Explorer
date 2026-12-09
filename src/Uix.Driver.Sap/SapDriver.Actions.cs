using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Sap.Com;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Sap;

/// <summary>
/// What the action pipeline needs to know about a SAP element (S30b): role, type and state, read on its lane (getters only). Pure data,
/// mapped to <c>ActionTargetState</c> by <c>SapActionableDriver.StateFor</c>.
/// </summary>
/// <param name="Kind">Component, table row or table cell.</param>
/// <param name="InGrid">A row or cell of a <c>grid-view</c> (ALV grid), not of a <c>table-control</c>.</param>
/// <param name="Bounds">The element's rectangle; for grid rows and cells (no geometry in the scripting API) the grid's.</param>
/// <param name="OwnBounds"><c>false</c> if <paramref name="Bounds"/> is the grid's: no hardware input (it would hit another cell).</param>
/// <param name="TopLevelWindow">The SAP window the element belongs to (its process decides the policy).</param>
public sealed record SapActionFacts(
    SapHandleKind Kind,
    string Role,
    string Type,
    bool Changeable,
    bool IsSensitive,
    bool? Selected,
    NodeBounds? Bounds,
    bool IsOffscreen,
    bool InGrid,
    bool OwnBounds,
    int ProcessId,
    long TopLevelWindow);

/// <summary>The semantic SAP methods (SPEC-PHASE6 §11.8); the executor maps each to members of <see cref="SapMembers.Action"/>.</summary>
public static class SapActionMethods
{
    /// <summary><c>Press()</c> of a button.</summary>
    public const string Press = "sap.press";

    /// <summary><c>Select()</c> of a tab, radio button or menu entry.</summary>
    public const string Select = "sap.select";

    /// <summary>Writes <c>Selected</c> of a check box (click toggles, select sets it).</summary>
    public const string SetSelected = "sap.setSelected";

    /// <summary><c>SetFocus()</c>.</summary>
    public const string SetFocus = "sap.setFocus";

    /// <summary>Writes <c>Text</c> of a field.</summary>
    public const string SetText = "sap.setText";

    /// <summary>Writes <c>Key</c> of a combo box.</summary>
    public const string SetKey = "sap.setKey";

    /// <summary><c>SetCurrentCell(row, column)</c> of a grid.</summary>
    public const string SetCurrentCell = "sap.setCurrentCell";

    /// <summary>Writes <c>SelectedRows</c> of a grid.</summary>
    public const string SelectRows = "sap.selectRows";

    /// <summary><c>SendVKey(n)</c> of a window, for one named key.</summary>
    public const string SendVKey = "sap.sendVKey";
}

/// <summary>Outcome of the check after a SAP action.</summary>
public enum SapVerification
{
    None,
    Passed,
    Failed,
}

/// <summary>One action as the executor plans it (the method and its arguments; never logged: <see cref="Text"/> may be a secret).</summary>
/// <param name="Text"><c>sap.setText</c>: the full new text (already including the old one when appending).</param>
/// <param name="Append"><c>sap.setText</c>: append to the current text (read on the lane, never for a password field).</param>
/// <param name="Selected"><c>sap.setSelected</c>: the new value; <c>null</c> = toggle.</param>
/// <param name="KeyText"><c>sap.setKey</c>: the entry by its text (or key).</param>
/// <param name="KeyNth"><c>sap.setKey</c>: the entry by its 1-based position.</param>
/// <param name="VKey"><c>sap.sendVKey</c>: the SAP virtual key number.</param>
public sealed record SapActionCommand(
    string Method, string? Text = null, bool Append = false, bool? Selected = null, string? KeyText = null, int? KeyNth = null, bool Additive = false,
    int VKey = -1, bool Sensitive = false)
{
    /// <summary>Redacted: the text appears only as its length.</summary>
    public override string ToString() => $"{Method}{(Text is null ? "" : $" <text redacted, {Text.Length} chars>")}";
}

public sealed partial class SapDriver
{
    /// <summary>Role, state and position of an element, read on its lane (getters only; never a password field's text).</summary>
    public async Task<SapActionFacts> ReadActionFactsAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        RequireTarget(handle);
        return await OnLaneAsync(handle.ProcessId, handle.Window, lane => lane.ActionFacts(handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The text of a field for the recorder and for appending; <c>null</c> for a password field (never read) or a non-field.</summary>
    public async Task<string?> ReadValueAsync(SapHandle handle, CancellationToken cancellationToken)
    {
        RequireTarget(handle);
        return await OnLaneAsync(handle.ProcessId, handle.Window, lane => lane.FieldValue(handle), Options.CallTimeout, optional: false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one action on the element's STA lane (CLAUDE.md invariants 3, 15, 26) in the phases of
    /// <see cref="WorkerPool{TContext}.InvokeActionAsync{T}"/>: everything before the dispatch only reads (a hung window or a busy
    /// session fails before anything is done); a call that does not return within <paramref name="returnDeadline"/> (a server round trip)
    /// is <c>Dispatched</c>, and the lane goes on with a fresh worker. Only the action executor calls this, with the grant it holds for
    /// exactly this action.
    /// </summary>
    internal async Task<ActionWorkerOutcome<SapVerification>> ActAsync(
        SapHandle handle, SapActionCommand command, SapActionGrant grant, TimeSpan prepareTimeout, TimeSpan returnDeadline, TimeSpan verifyDeadline,
        CancellationToken cancellationToken)
    {
        RequireTarget(handle);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(grant);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await PingAsync(handle.Window, cancellationToken).ConfigureAwait(false);
        var lane = WorkerLane.ForProcess(handle.ProcessId);
        return await _pool.Value.InvokeActionAsync(
            lane,
            (ctx, gate) => RunOnLane(ctx, lane, handle.ProcessId, call => call.Act(handle, command, gate), cancellationToken, grant),
            prepareTimeout, returnDeadline, verifyDeadline, cancellationToken).ConfigureAwait(false);
    }

    private static void RequireTarget(SapHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.Kind == SapHandleKind.Root || handle.Window == 0)
        {
            throw new ArgumentException("The sap driver root is no action target.", nameof(handle));
        }
    }

    private sealed partial class LaneCall
    {
        public SapActionFacts ActionFacts(SapHandle handle)
        {
            var (_, calibration) = WindowContext(handle);
            var node = DescribeHandle(handle, calibration);
            var info = node.Info!;
            var inGrid = false;
            var bounds = info.Bounds;
            var ownBounds = true;
            if (handle.Kind != SapHandleKind.Component)
            {
                var (type, subType) = TypeOf(Resolve(handle));
                inGrid = SapVocabulary.IsGrid(type, subType);
                if (bounds is null && !info.IsOffscreen)
                {
                    // A loaded grid row/cell has no rectangle of its own: the grid's stands for "visible", never for a hardware point.
                    bounds = DescribeHandle(handle.Table, calibration).Info?.Bounds;
                    ownBounds = false;
                }
            }

            return new SapActionFacts(
                handle.Kind, info.Role, info.Type, info.Changeable, info.IsSensitive, info.Selected, bounds, info.IsOffscreen, inGrid, ownBounds,
                ProcessId, handle.Window);
        }

        public string? FieldValue(SapHandle handle)
        {
            if (handle.Kind != SapHandleKind.Component)
            {
                return null;
            }

            var component = Resolve(handle);
            var (type, _) = TypeOf(component);
            return SapVocabulary.IsSensitiveType(type) || !SapVocabulary.IsFieldType(type) ? null : Call.GetString(component, SapMembers.Text) ?? "";
        }

        /// <summary>
        /// The action: everything up to <see cref="DispatchGate.Begin"/> reads (session busy, screen, element); then exactly one mutating
        /// call; then the check (never a password field's text).
        /// </summary>
        public SapVerification Act(SapHandle handle, SapActionCommand command, DispatchGate gate)
        {
            try
            {
                return ActResolved(handle, command, gate);
            }
            catch (Exception ex) when (gate.HasBegun && ex is not (ActionFailedException or OperationCanceledException))
            {
                // The mutating call was sent (invariant 17): never report "not executed", the caller must not retry blindly.
                throw new ActionFailedException(
                    "driverError", $"SAP reported an error after the action was sent ({ex.GetType().Name}); check the screen before acting again.",
                    partial: true, ex);
            }
        }

        private SapVerification ActResolved(SapHandle handle, SapActionCommand command, DispatchGate gate)
        {
            var target = Resolve(handle); // the session is checked for Busy and for the screen here
            var (type, subType) = TypeOf(target);
            if (handle.Kind == SapHandleKind.Cell && SapVocabulary.IsTableControl(type))
            {
                // A table-control cell is a real component (GetCell of a loaded row); the action goes to it, nothing is scrolled.
                var shape = Shape(target, type, subType);
                var column = IndexOf(shape.Columns, handle.Column ?? "");
                if (column < 0 || !shape.IsLoaded(handle.Row))
                {
                    throw new ElementStaleException($"The SAP table cell {handle.Row}/{handle.Column} is not loaded any more. Query the tree again.");
                }

                var cell = TableCell(target, shape, handle.Row, column);
                try
                {
                    return ActOn(handle, cell, TypeOf(cell), command, gate);
                }
                finally
                {
                    Call.Release(cell);
                }
            }

            return ActOn(handle, target, (type, subType), command, gate);
        }

        private SapVerification ActOn(SapHandle handle, SapRef target, (string Type, string? SubType) kind, SapActionCommand command, DispatchGate gate)
        {
            var (type, subType) = kind;
            switch (command.Method)
            {
                case SapActionMethods.Press:
                    Dispatch(gate, () => Call.Act(target, SapMembers.Press));
                    return SapVerification.None;

                case SapActionMethods.Select:
                    Dispatch(gate, () => Call.Act(target, SapMembers.Select));
                    return SapVerification.None;

                case SapActionMethods.SetFocus when handle.Kind == SapHandleKind.Cell && SapVocabulary.IsGrid(type, subType):
                    // The focus of a grid cell is its current cell (FocusAsync before hardware input asks every cell for SetFocus).
                    Dispatch(gate, () => Call.Act(target, SapMembers.SetCurrentCell, SapValue.Of(handle.Row), SapValue.Of(handle.Column ?? "")));
                    return SapVerification.None;

                case SapActionMethods.SetFocus:
                    Dispatch(gate, () => Call.Act(target, SapMembers.SetFocus));
                    return SapVerification.None;

                case SapActionMethods.SetSelected:
                {
                    var value = command.Selected ?? !Call.GetBool(target, SapMembers.Selected);
                    Dispatch(gate, () => Call.Put(target, SapMembers.Selected, SapValue.Of(value)));
                    return Verify(() => Call.GetBool(target, SapMembers.Selected) == value);
                }

                case SapActionMethods.SetText:
                {
                    var sensitive = SapVocabulary.IsSensitiveType(type);
                    if (sensitive && !command.Sensitive)
                    {
                        // The guard saw a normal field (as MSAA, review S21b): never type into a field that turned sensitive since.
                        throw new ElementStaleException("The field turned into a password field after the checks; nothing was typed.");
                    }

                    if (!Call.GetBool(target, SapMembers.Changeable))
                    {
                        throw new ActionNotActionableException("notEditable", "The SAP field is not changeable (any more).", TimeSpan.Zero, 1);
                    }

                    var text = command.Text ?? "";
                    if (command.Append)
                    {
                        if (sensitive)
                        {
                            throw new ActionNotActionableException("unsupported", "A password field cannot be appended to semantically.", TimeSpan.Zero, 1);
                        }

                        text = (Call.GetString(target, SapMembers.Text) ?? "") + text;
                    }

                    Dispatch(gate, () => Call.Put(target, SapMembers.Text, SapValue.Of(text)));
                    if (sensitive)
                    {
                        return SapVerification.None; // never read back (invariant 19)
                    }

                    return Verify(() => string.Equals(Call.GetString(target, SapMembers.Text) ?? "", text, StringComparison.Ordinal));
                }

                case SapActionMethods.SetKey:
                {
                    var entries = ComboEntries(target);
                    // By text first (what the user sees), then by key; never a mix that silently picks another entry.
                    var index = command.KeyText is { } wanted
                        ? entries.FindIndex(e => string.Equals(e.Value, wanted, StringComparison.Ordinal)) is var byText and >= 0
                            ? byText
                            : entries.FindIndex(e => string.Equals(e.Key, wanted, StringComparison.Ordinal))
                        : command.KeyNth is { } nth && nth >= 1 && nth <= entries.Count ? nth - 1 : -1;
                    if (index < 0)
                    {
                        throw new ActionNotActionableException("notFound", "The combo box has no such entry.", TimeSpan.Zero, 0);
                    }

                    var key = entries[index].Key;
                    Dispatch(gate, () => Call.Put(target, SapMembers.Key, SapValue.Of(key)));
                    return Verify(() => string.Equals(Call.GetString(target, SapMembers.Key), key, StringComparison.Ordinal));
                }

                case SapActionMethods.SetCurrentCell:
                {
                    RequireGrid(type, subType);
                    Dispatch(gate, () => Call.Act(target, SapMembers.SetCurrentCell, SapValue.Of(handle.Row), SapValue.Of(handle.Column ?? "")));
                    return SapVerification.None;
                }

                case SapActionMethods.SelectRows:
                {
                    RequireGrid(type, subType);
                    var rows = handle.Row.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (command.Additive && Call.GetString(target, SapMembers.SelectedRows) is { Length: > 0 } current)
                    {
                        rows = current + "," + rows;
                    }

                    Dispatch(gate, () => Call.Put(target, SapMembers.SelectedRows, SapValue.Of(rows)));
                    return SapVerification.None;
                }

                case SapActionMethods.SendVKey:
                {
                    if (command.VKey < 0)
                    {
                        throw new ActionNotActionableException("unsupported", "SendVKey takes one named key.", TimeSpan.Zero, 1);
                    }

                    // The key goes to the element's SAP window (wnd[n]), as a key pressed while the window is active; SAP's focus stays.
                    var window = SapVocabulary.IsWindowType(type) ? target : Resolve(handle.WindowObject);
                    Dispatch(gate, () => Call.Act(window, SapMembers.SendVKey, SapValue.Of(command.VKey)));
                    return SapVerification.None;
                }

                default:
                    throw new ActionNotActionableException("unsupported", $"'{command.Method}' is no SAP action.", TimeSpan.Zero, 1);
            }
        }

        private List<(string Key, string Value)> ComboEntries(SapRef combo)
        {
            var entries = new List<(string, string)>();
            var collection = Call.TryGet(combo, SapMembers.Entries);
            if (collection.Kind != SapValueKind.Object)
            {
                return entries;
            }

            foreach (var item in Call.Items(collection.Object, Options.MaxTableRows))
            {
                if (item.Kind == SapValueKind.Object)
                {
                    entries.Add((Call.GetString(item.Object, SapMembers.Key) ?? "", Call.GetString(item.Object, SapMembers.Value) ?? ""));
                }
            }

            return entries;
        }

        private static void RequireGrid(string type, string? subType)
        {
            if (!SapVocabulary.IsGrid(type, subType))
            {
                throw new ActionNotActionableException("unsupported", "Rows and cells of a table control have no semantic SAP action.", TimeSpan.Zero, 1);
            }
        }

        /// <summary>
        /// The single mutating call between <see cref="DispatchGate.Begin"/> and <see cref="DispatchGate.End"/>. Cancellation and the
        /// grant are checked before <c>Begin</c>, so a cancelled action is never reported as sent.
        /// </summary>
        private void Dispatch(DispatchGate gate, Action call)
        {
            Call.EnsureCanAct();
            gate.Dispatch(call);
        }

        /// <summary>
        /// The check after the dispatch: a re-read that fails (the action started a server round trip or changed the screen) leaves the
        /// result unverified instead of turning a sent action into an error.
        /// </summary>
        private static SapVerification Verify(Func<bool> check)
        {
            try
            {
                return check() ? SapVerification.Passed : SapVerification.Failed;
            }
            catch (Exception ex) when (ex is SapComException or ElementStaleException or TimeoutException)
            {
                return SapVerification.None;
            }
        }
    }
}
