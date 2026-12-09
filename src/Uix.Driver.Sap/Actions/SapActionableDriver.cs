using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Sap.Actions;

/// <summary>
/// The SAP side of the action pipeline (S30b, SPEC-PHASE6 §11.8): reads the target state for the waiter and for <c>dryRun</c> (getters
/// only, also in a read-only daemon) and chooses the semantic method from the element's role. The OK-code field is marked as a command
/// field, so the guard allows <c>type</c>/<c>sendKeys</c> into it only with <c>actions.sap.allowOkCode</c>.
/// </summary>
public sealed class SapActionableDriver(SapDriver driver) : IActionableDriver
{
    public string Tech => SapDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var facts = await driver.ReadActionFactsAsync(Handle(node), cancellationToken).ConfigureAwait(false);
        return StateFor(facts, request);
    }

    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var target = Handle(node);

        // As for MSAA: the window under the point must belong to the target's window, then the SAP hit test there must land on the
        // element or inside it.
        var (_, root) = WindowProbe.ProcessIdsAt(point.X, point.Y);
        if (root == 0 || root != target.ProcessId)
        {
            return false;
        }

        var hit = await driver.FromPointAsync(point.X, point.Y, cancellationToken).ConfigureAwait(false);
        return hit is not null && Inside(hit.Handle, target);
    }

    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        var handle = Handle(node);
        if (node is SapNode { Info.IsSensitive: true })
        {
            return FieldValue.Secret; // never read (CLAUDE.md invariant 19)
        }

        var facts = await driver.ReadActionFactsAsync(handle, cancellationToken).ConfigureAwait(false);
        if (facts.IsSensitive)
        {
            return FieldValue.Secret;
        }

        return IsField(facts.Role) && facts.Kind == SapHandleKind.Component
            ? FieldValue.Of(await driver.ReadValueAsync(handle, cancellationToken).ConfigureAwait(false))
            : FieldValue.Unsupported;
    }

    /// <summary>Maps the facts to the driver-neutral state and the semantic method (pure, unit-tested).</summary>
    public static ActionTargetState StateFor(SapActionFacts facts, ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(request);
        var tableCell = facts is { Kind: SapHandleKind.Cell, InGrid: false };
        var editable = facts.Changeable && (facts.Kind == SapHandleKind.Component && IsField(facts.Role) || tableCell && IsFieldType(facts.Type));
        var focusable = facts.Kind == SapHandleKind.Component && !IsWindow(facts.Role) || facts.Kind == SapHandleKind.Cell;
        var (method, unsupported) = SemanticFor(facts, request, editable);
        return new ActionTargetState
        {
            // SAP has no "enabled": a disabled button/tab/box is not changeable. Read-only fields can still take the focus (type checks
            // IsEditable), labels, containers and cells are fine.
            IsEnabled = facts.Changeable || IsField(facts.Role) || !IsInteractive(facts.Role) || facts.Kind != SapHandleKind.Component,
            IsOffscreen = facts.IsOffscreen || facts.Bounds is not { IsEmpty: false },
            Bounds = facts.Bounds,
            IsEditable = editable,
            IsSensitive = facts.IsSensitive,
            IsFocusable = focusable,
            HasFocus = null,
            ProcessId = facts.ProcessId,
            TopLevelWindow = facts.TopLevelWindow,
            SemanticMethod = method,
            SemanticMayBlock = false, // a server round trip only delays the return: "dispatched" + TargetBusy after 1 s (SPEC-PHASE6 §11.8)
            HardwarePossible = HardwarePossible(facts, request),
            CanScrollIntoView = false, // scrolling is a state change in SAP (and grids load rows from the server)
            IsCommandField = facts.Role == SapVocabulary.OkCodeRole,
            UnsupportedDetail = unsupported,
        };
    }

    private static (string? Method, string? Unsupported) SemanticFor(SapActionFacts facts, ActionRequest request, bool editable)
    {
        var role = facts.Role;
        var component = facts.Kind == SapHandleKind.Component;
        var gridCell = facts is { Kind: SapHandleKind.Cell, InGrid: true };
        var gridRow = facts is { Kind: SapHandleKind.Row, InGrid: true };
        var tableCell = facts is { Kind: SapHandleKind.Cell, InGrid: false };
        var checkCell = tableCell && facts.Type == "GuiCheckBox";
        switch (request.Kind)
        {
            case ActionKind.Click:
                if (!request.IsPlainClick)
                {
                    return (null, "(right, middle and double clicks, modifiers and offsets need hardware input)");
                }

                return component && role == "button" ? (SapActionMethods.Press, null)
                    : component && IsSelectable(role) ? (SapActionMethods.Select, null)
                    : component && role == "check-box" ? (SapActionMethods.SetSelected, null)
                    : component && (IsField(role) || role == "combo-box") ? (SapActionMethods.SetFocus, null)
                    : gridCell ? (SapActionMethods.SetCurrentCell, null)
                    : checkCell && facts.Changeable ? (SapActionMethods.SetSelected, null)
                    : tableCell ? (SapActionMethods.SetFocus, null)
                    : (null, "(the SAP element has no semantic click; use hardware input)");

            case ActionKind.Invoke:
                return component && role == "button" ? (SapActionMethods.Press, null)
                    : component && IsSelectable(role) ? (SapActionMethods.Select, null)
                    : component && role == "check-box" ? (SapActionMethods.SetSelected, null)
                    : (null, "(only buttons, tabs, radio buttons, menu entries and check boxes can be invoked)");

            case ActionKind.Type:
                if (!editable)
                {
                    return (null, "(the element is not a changeable SAP text field)");
                }

                return !request.Replace && facts.IsSensitive
                    ? (null, "(a password field cannot be appended to semantically; use replace or hardware input)")
                    : (SapActionMethods.SetText, null);

            case ActionKind.Select:
                if (request.SelectsItemOfContainer)
                {
                    return component && role == "combo-box" ? (SapActionMethods.SetKey, null) : (null, "(only a SAP combo box has entries to select)");
                }

                return component && IsSelectable(role) ? (SapActionMethods.Select, null)
                    : component && role == "check-box" ? (SapActionMethods.SetSelected, null)
                    : gridRow ? (SapActionMethods.SelectRows, null)
                    : gridCell ? (SapActionMethods.SetCurrentCell, null)
                    : checkCell && facts.Changeable ? (SapActionMethods.SetSelected, null)
                    : (null, "(the element cannot be selected: rows of a table control have no semantic selection; name an entry with itemText/itemNth on a combo box)");

            case ActionKind.Focus:
                return gridCell ? (SapActionMethods.SetCurrentCell, null)
                    : tableCell || component && !IsWindow(role) ? (SapActionMethods.SetFocus, null)
                    : (null, "(the element cannot take the focus)");

            case ActionKind.SendKeys:
                // The key goes to the element's SAP window (SendVKey on wnd[n]); SAP's focus does not move (focus first for F4 etc.).
                return SapVirtualKeys.Of(request.Keys) is not null
                    ? (SapActionMethods.SendVKey, null)
                    : (null, "(SAP takes only one named key semantically: Enter, F1–F12, Shift+F1–F12, Ctrl+F1–F12, Ctrl+Shift+F1–F12)");

            default:
                return (null, null);
        }
    }

    private static bool HardwarePossible(SapActionFacts facts, ActionRequest request) => facts.OwnBounds && request.Kind switch
    {
        ActionKind.Click or ActionKind.SendKeys => true,
        ActionKind.Type => facts.Changeable && (facts.Kind == SapHandleKind.Component && IsField(facts.Role) || facts is { Kind: SapHandleKind.Cell, InGrid: false } && IsFieldType(facts.Type)),
        _ => false,
    };

    /// <summary>Roles whose <c>Select()</c> is the click (tabs, radio buttons, menu entries).</summary>
    public static bool IsSelectable(string role) => role is "tab" or "radio-button" or "menu";

    private static bool IsFieldType(string type) => SapVocabulary.IsFieldType(type);

    public static bool IsField(string role) => role is "text-field" or "ctext-field" or SapVocabulary.PasswordRole or SapVocabulary.OkCodeRole;

    private static bool IsWindow(string role) => role is SapVocabulary.MainWindowRole or SapVocabulary.ModalWindowRole;

    private static bool IsInteractive(string role) => IsField(role) || IsSelectable(role) || role is "button" or "check-box" or "combo-box";

    /// <summary>The hit is the target or lies inside it (same session and screen; ids are paths, rows and cells belong to their table).</summary>
    private static bool Inside(SapHandle hit, SapHandle target)
    {
        if (hit.ProcessId != target.ProcessId || !string.Equals(hit.SessionPath, target.SessionPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(hit.Identity, target.Identity, StringComparison.Ordinal))
        {
            return true;
        }

        return target.Kind == SapHandleKind.Component && hit.Id.StartsWith(target.Id + "/", StringComparison.OrdinalIgnoreCase);
    }

    internal static SapHandle Handle(INode node) => node is SapNode { Handle: { Kind: not SapHandleKind.Root } handle }
        ? handle
        : throw new ArgumentException($"Not a SAP element: {node?.Tech ?? "null"}.", nameof(node));
}

/// <summary>
/// SAP virtual keys for <c>SendVKey</c> (public SAP GUI Scripting documentation): Enter = 0, F1–F12 = 1–12, Shift+F1–F12 = 13–24,
/// Ctrl+F1–F12 = 25–36, Ctrl+Shift+F1–F12 = 37–48. Only one chord, pressed once.
/// </summary>
public static class SapVirtualKeys
{
    public static int? Of(KeySequence? keys)
    {
        if (keys is not { Chords: [var chord] } || chord.Count != 1 || (chord.Modifiers & KeyModifiers.Alt) != 0)
        {
            return null;
        }

        if (chord.Key == "Enter")
        {
            return chord.Modifiers == KeyModifiers.None ? 0 : null;
        }

        if (chord.Key.Length is < 2 or > 3 || chord.Key[0] != 'F' || !int.TryParse(chord.Key.AsSpan(1), out var n) || n is < 1 or > 12)
        {
            return null;
        }

        return chord.Modifiers switch
        {
            KeyModifiers.None => n,
            KeyModifiers.Shift => 12 + n,
            KeyModifiers.Ctrl => 24 + n,
            KeyModifiers.Ctrl | KeyModifiers.Shift => 36 + n,
            _ => null,
        };
    }
}
