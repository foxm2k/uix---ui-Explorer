using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows.Threading;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa.Actions;

/// <summary>
/// The work of one MSAA action on its STA lane (raw pointers, never used off the lane thread). Everything before
/// <see cref="DispatchGate.Begin"/> only reads; the single mutating call follows; verification re-reads the state or value
/// (never the value of a protected field, CLAUDE.md invariant 19).
/// </summary>
internal static unsafe class MsaaActionWork
{
    public static MsaaVerification Execute(MsaaActionTarget target, ActionRequest request, int maxChildren, DispatchGate gate)
    {
        var obj = (IAccessible*)target.Object;
        var childId = target.ChildId;
        switch (request.Kind)
        {
            case ActionKind.Type:
                return Type(target, obj, childId, request, gate);

            case ActionKind.Focus:
            {
                var hr = Dispatch(gate, () => MsaaActionCalls.Select(obj, MsaaActionCalls.SelFlagTakeFocus, childId));
                Check(hr, "accSelect");
                return StateCheck(obj, childId, MsaaActionableDriver.StateFocused);
            }

            case ActionKind.Select:
            {
                var (owner, id) = request.SelectsItemOfContainer ? FindItem(target, obj, request, maxChildren) : ((nint)obj, childId);
                var item = (IAccessible*)owner;
                var flags = request.Additive
                    ? MsaaActionCalls.SelFlagAddSelection
                    : MsaaActionCalls.SelFlagTakeSelection | MsaaActionCalls.SelFlagTakeFocus;
                var hr = Dispatch(gate, () => MsaaActionCalls.Select(item, flags, id));
                Check(hr, "accSelect");
                return StateCheck(item, id, MsaaActionableDriver.StateSelected);
            }

            case ActionKind.Click or ActionKind.Invoke:
            {
                if (AccessibleCalls.GetDefaultAction(obj, childId, out var name) != AccessibleCalls.SOk || string.IsNullOrEmpty(name))
                {
                    throw new ActionNotActionableException("unsupported", "The MSAA element has no default action (any more).", TimeSpan.Zero, 1);
                }

                var hr = Dispatch(gate, () => MsaaActionCalls.DoDefaultAction(obj, childId));
                Check(hr, "accDoDefaultAction");
                return MsaaVerification.None;
            }

            default:
                throw new ActionNotActionableException("unsupported", $"'{request.Kind}' has no semantic MSAA way.", TimeSpan.Zero, 1);
        }
    }

    private static MsaaVerification Type(MsaaActionTarget target, IAccessible* obj, int childId, ActionRequest request, DispatchGate gate)
    {
        var secret = (target.Info.State & MsaaDriver.StateProtected) != 0;
        if (secret && !request.Sensitive)
        {
            // The guard saw a normal field (review S21b, invariants 16/19): never type into a field that turned sensitive since.
            throw new ElementStaleException("The field turned into a protected field after the checks; nothing was typed.");
        }

        string text;
        if (request.Replace)
        {
            text = request.Text!;
        }
        else
        {
            if (secret || AccessibleCalls.GetValue(obj, childId, out var current) < 0)
            {
                throw new ActionNotActionableException("unsupported", "The current value cannot be read, so it cannot be appended to semantically.", TimeSpan.Zero, 1);
            }

            text = (current ?? "") + request.Text;
        }

        var hr = Dispatch(gate, () => MsaaActionCalls.PutValue(obj, childId, text));
        Check(hr, "put_accValue");
        if (secret)
        {
            return MsaaVerification.None;
        }

        return AccessibleCalls.GetValue(obj, childId, out var after) >= 0
            ? string.Equals(after ?? "", text, StringComparison.Ordinal) ? MsaaVerification.Passed : MsaaVerification.Failed
            : MsaaVerification.None;
    }

    /// <summary>
    /// The item of a container by <c>itemText</c> (exact name) or <c>itemNth</c> (1-based over the selectable items in document
    /// order): the container's children, and the children of a list inside it (the drop-down list of a combo box).
    /// </summary>
    private static (nint Owner, int ChildId) FindItem(MsaaActionTarget target, IAccessible* container, ActionRequest request, int maxChildren)
    {
        if (target.Info.Path.IsSimple)
        {
            throw new ActionNotActionableException("unsupported", "A simple element has no items.", TimeSpan.Zero, 1);
        }

        var items = new List<(nint Owner, int ChildId, string? Name, int State)>();
        Collect(target.Call, container, items, maxChildren, depth: 0);
        var selectable = items.Where(i => (i.State & MsaaActionableDriver.StateSelectable) != 0).ToList();
        var index = request.ItemText is { } text
            ? selectable.FindIndex(i => string.Equals(i.Name, text, StringComparison.Ordinal))
            : request.ItemNth is { } nth && nth >= 1 && nth <= selectable.Count ? nth - 1 : -1;
        if (index < 0)
        {
            throw new ActionNotActionableException("notFound", "The container has no such selectable item.", TimeSpan.Zero, 0);
        }

        var item = selectable[index];
        if ((item.State & MsaaActionableDriver.StateUnavailable) != 0)
        {
            throw new ActionNotActionableException("notEnabled", "The item is disabled.", TimeSpan.Zero, 1);
        }

        return (item.Owner, item.ChildId);
    }

    private static void Collect(MsaaCall call, IAccessible* obj, List<(nint, int, string?, int)> items, int maxChildren, int depth)
    {
        if (AccessibleCalls.GetChildren(obj, maxChildren, out var children) < 0)
        {
            return;
        }

        foreach (var child in children)
        {
            if (child.Object is null)
            {
                Add(obj, child.ChildId, items);
                continue;
            }

            var owned = call.Scope.Own(child.Object); // released when the call ends, on this thread
            if (AccessibleCalls.GetRole(owned, 0, out var role, out _) < 0)
            {
                continue;
            }

            if (role == MsaaActionableDriver.RoleList && depth == 0)
            {
                Collect(call, owned, items, maxChildren, depth + 1); // the drop-down list of a combo box
            }
            else
            {
                Add(owned, 0, items);
            }
        }
    }

    private static void Add(IAccessible* owner, int childId, List<(nint, int, string?, int)> items)
    {
        if (AccessibleCalls.GetState(owner, childId, out var state) < 0)
        {
            return;
        }

        AccessibleCalls.GetName(owner, childId, out var name);
        items.Add(((nint)owner, childId, name, state));
    }

    /// <summary>The single mutating call between <see cref="DispatchGate.Begin"/> and <see cref="DispatchGate.End"/>.</summary>
    private static int Dispatch(DispatchGate gate, Func<int> call)
    {
        gate.Begin();
        try
        {
            return call();
        }
        finally
        {
            gate.End();
        }
    }

    /// <summary>A failed call returned: not implemented → nothing was done (<c>unsupported</c>); gone → stale; else a driver error.</summary>
    private static void Check(int hr, string what)
    {
        if (hr >= 0)
        {
            return;
        }

        if (MsaaActionCalls.IsNotImplemented(hr))
        {
            throw new ActionNotActionableException("unsupported", $"The application does not implement {what} for this element (0x{hr:X8}).", TimeSpan.Zero, 1);
        }

        if (MsaaErrors.IsGone(hr) || MsaaErrors.IsAccessDenied(hr))
        {
            throw MsaaErrors.ToException(hr, what);
        }

        throw new ActionFailedException("driverError", $"{what} failed (0x{hr:X8}).");
    }

    private static MsaaVerification StateCheck(IAccessible* obj, int childId, int flag) =>
        AccessibleCalls.GetState(obj, childId, out var state) < 0 ? MsaaVerification.None
        : (state & flag) != 0 ? MsaaVerification.Passed
        : MsaaVerification.Failed;
}
