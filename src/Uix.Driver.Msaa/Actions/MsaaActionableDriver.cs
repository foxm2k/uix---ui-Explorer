using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Msaa.Actions;

/// <summary>
/// The MSAA side of the action pipeline (S21b, SPEC-PHASE4 §5, §6.3): reads the target state for the waiter and for <c>dryRun</c>
/// (getters only, also in a read-only daemon) and chooses the semantic method. Whether a server implements a call is decided before
/// the dispatch from <c>get_accDefaultAction</c> and the states (no default action → <c>auto</c> clicks by hardware, AK-MS2).
/// </summary>
public sealed class MsaaActionableDriver(MsaaDriver driver) : IActionableDriver
{
    public const string DoDefaultAction = "msaa.doDefaultAction";
    public const string Select = "msaa.select";
    public const string PutValue = "msaa.putValue";

    public const int StateUnavailable = 0x1;
    public const int StateSelected = 0x2;
    public const int StateFocused = 0x4;
    public const int StateReadOnly = 0x40;
    public const int StateFocusable = 0x100000;
    public const int StateSelectable = 0x200000;

    public const int RoleTable = 24;
    public const int RoleList = 33;
    public const int RoleOutline = 35;
    public const int RoleText = 42;
    public const int RoleComboBox = 46;
    public const int RolePageTabList = 60;

    public string Tech => MsaaDriver.TechName;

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

        // As for UIA: the window under the point must belong to the target's top-level window, then the MSAA hit test there must
        // land on the element or inside it (a list item of a target list).
        var (_, root) = WindowProbe.ProcessIdsAt(point.X, point.Y);
        var expected = state.TopLevelWindow != 0 ? WindowProbe.ProcessIdOf((nint)state.TopLevelWindow) : state.ProcessId;
        if (root == 0 || root != expected)
        {
            return false;
        }

        var hit = await driver.FromPointAsync(point.X, point.Y, cancellationToken).ConfigureAwait(false);
        if (hit is null)
        {
            return false;
        }

        if (Same(hit.Handle, target))
        {
            return true;
        }

        // The INode overload never binds: the hit is not in the element registry (invariant 15).
        var path = await driver.GetPathAsync((INode)hit, cancellationToken).ConfigureAwait(false);
        return path.OfType<MsaaNode>().Any(n => Same(n.Handle, target));
    }

    /// <summary>Maps the facts to the driver-neutral state and the semantic method (pure, unit-tested).</summary>
    public static ActionTargetState StateFor(MsaaActionFacts facts, ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(request);
        var editable = facts.RoleValue == RoleText && (facts.State & StateReadOnly) == 0;
        var focusable = (facts.State & StateFocusable) != 0;
        var (method, unsupported) = SemanticFor(facts, request, editable, focusable);
        return new ActionTargetState
        {
            IsEnabled = (facts.State & StateUnavailable) == 0,
            IsOffscreen = facts.Bounds is not { IsEmpty: false } || (facts.State & (MsaaVocabulary.StateInvisible | MsaaVocabulary.StateOffscreen)) != 0,
            Bounds = facts.Bounds,
            IsEditable = editable,
            IsSensitive = (facts.State & MsaaDriver.StateProtected) != 0,
            IsFocusable = focusable,
            HasFocus = (facts.State & StateFocused) != 0,
            ProcessId = facts.ProcessId,
            TopLevelWindow = facts.TopLevelWindow,
            SemanticMethod = method,
            SemanticMayBlock = false, // SPEC-PHASE4 §5.8: accDoDefaultAction is the non-blocking way; a late return is "dispatched" anyway
            HardwarePossible = HardwarePossible(facts, request),
            CanScrollIntoView = false,
            UnsupportedDetail = unsupported,
        };
    }

    /// <summary>Roles whose items <c>action.select</c> can pick with <c>itemText</c>/<c>itemNth</c>.</summary>
    public static bool IsContainer(int role) => role is RoleList or RoleComboBox or RoleOutline or RolePageTabList or RoleTable;

    private static (string? Method, string? Unsupported) SemanticFor(MsaaActionFacts facts, ActionRequest request, bool editable, bool focusable)
    {
        switch (request.Kind)
        {
            case ActionKind.Click:
                if (!request.IsPlainClick)
                {
                    return (null, "(right, middle and double clicks, modifiers and offsets need hardware input)");
                }

                return facts.DefaultAction is not null ? (DoDefaultAction, null) : (null, "(the element has no MSAA default action)");

            case ActionKind.Invoke:
                return facts.DefaultAction is not null ? (DoDefaultAction, null) : (null, "(the element has no MSAA default action; try action.click)");

            case ActionKind.Type:
                if (!editable)
                {
                    return (null, "(the element is read-only or not a text field)");
                }

                // Appending needs the current value; never read for a protected field.
                return !request.Replace && ((facts.State & MsaaDriver.StateProtected) != 0 || !facts.ValueReadable)
                    ? (null, "(appending needs a readable, unprotected value; use hardware input)")
                    : (PutValue, null);

            case ActionKind.Select:
                if (request.SelectsItemOfContainer)
                {
                    return IsContainer(facts.RoleValue) ? (Select, null) : (null, "(the element is not a list or combo box)");
                }

                return (facts.State & StateSelectable) != 0
                    ? (Select, null)
                    : (null, "(the element is not a selectable item; name an item with itemText/itemNth on its container)");

            case ActionKind.Focus:
                return focusable ? (Select, null) : (null, "(the element is not keyboard-focusable)");

            default:
                return (null, null); // sendKeys: hardware only
        }
    }

    private static bool HardwarePossible(MsaaActionFacts facts, ActionRequest request) => request.Kind switch
    {
        ActionKind.Click or ActionKind.SendKeys or ActionKind.Type => true,
        ActionKind.Select => !request.SelectsItemOfContainer && (facts.State & StateSelectable) != 0,
        _ => false,
    };

    private static bool Same(MsaaHandle a, MsaaHandle b) =>
        a.ProcessId == b.ProcessId && string.Equals(a.Identity, b.Identity, StringComparison.Ordinal);

    internal static MsaaHandle Handle(INode node) => node is MsaaNode { Handle: { IsDriverRoot: false } handle }
        ? handle
        : throw new ArgumentException($"Not an MSAA element: {node?.Tech ?? "null"}.", nameof(node));
}
