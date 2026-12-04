using System.Diagnostics;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Java.Actions;

/// <summary>
/// The work of one Java action on the bridge's call thread. Before <see cref="DispatchGate.Begin"/> it only reads; then the
/// mutating call(s) follow; verification polls briefly (Swing applies changes on its event dispatch thread). Password text is never
/// read (CLAUDE.md invariant 19). Every reference read here is transient and released with the job's session (invariant 15).
/// </summary>
internal static class JavaActionWork
{
    /// <summary>How long a verification waits for Swing to apply the change.</summary>
    private static readonly TimeSpan s_settle = TimeSpan.FromMilliseconds(600);

    private static readonly HashSet<string> s_containers = new(StringComparer.Ordinal) { "list", "combo-box", "tree", "page-tab-list", "table" };

    public static JavaVerification Execute(JavaActionTarget target, ActionRequest request, DispatchGate gate)
    {
        var s = target.Session;
        var (vm, reference) = (target.VmId, target.Reference);
        switch (request.Kind)
        {
            case ActionKind.Click or ActionKind.Invoke:
            {
                // Probe P5: action names are localized ("Klicken"); the default action is the first one, never a fixed string.
                var action = (target.Raw.Action ? s.Actions(vm, reference) : []).FirstOrDefault(a => a.Length > 0)
                    ?? throw new ActionNotActionableException("unsupported", "The Java element has no action (any more).", TimeSpan.Zero, 1);
                var ok = Dispatch(gate, () => s.DoAction(vm, reference, action));
                return ok ? JavaVerification.None : throw new ActionFailedException("driverError", "doAccessibleActions reported a failure.");
            }

            case ActionKind.Type:
            {
                var secret = JavaDriver.IsPasswordText(target.Role);
                if (secret && !request.Sensitive)
                {
                    // The guard saw a normal field (review S21b, invariants 16/19): never type into a field that turned sensitive since.
                    throw new ElementStaleException("The field turned into password text after the checks; nothing was typed.");
                }

                if (!target.Raw.Text || !target.States.Contains("editable"))
                {
                    throw new ActionNotActionableException("notEditable", "The Java element is not editable text.", TimeSpan.Zero, 1);
                }

                string text;
                if (request.Replace)
                {
                    text = request.Text!;
                }
                else
                {
                    var current = secret ? null : s.Text(vm, reference, JavaDriver.MaxActionText);
                    text = (current ?? throw new ActionNotActionableException(
                        "unsupported", "The current text cannot be read, so it cannot be appended to semantically.", TimeSpan.Zero, 1)) + request.Text;
                }

                if (text.Length > JavaDriver.MaxSetText)
                {
                    throw new ActionNotActionableException(
                        "unsupported", $"The text is too long for the Java Access Bridge (at most {JavaDriver.MaxSetText} characters); use hardware input.", TimeSpan.Zero, 1);
                }

                var ok = Dispatch(gate, () => s.SetTextContents(vm, reference, text));
                if (!ok)
                {
                    throw new ActionFailedException("driverError", "setTextContents reported a failure.");
                }

                return secret ? JavaVerification.None : Poll(() => s.Text(vm, reference, JavaDriver.MaxActionText) is { } after ? after == text : null);
            }

            case ActionKind.Focus:
            {
                // Side effect (SPEC-PHASE4 §6.4): Swing brings the Java window to the front.
                var ok = Dispatch(gate, () => s.RequestFocus(vm, reference));
                if (!ok)
                {
                    throw new ActionFailedException("driverError", "requestFocus reported a failure.");
                }

                return Poll(() => s.Info(vm, reference) is { } info ? JavaVocabulary.States(info.StatesEnUs).Contains("focused") : null);
            }

            case ActionKind.Select:
            {
                var (container, index, comboBox) = request.SelectsItemOfContainer ? ItemOfContainer(target, request) : ContainerOfItem(target);
                gate.Begin();
                try
                {
                    // A JComboBox selects with "add" (and has no empty selection); a list replaces by clearing first.
                    if (!request.Additive && !comboBox)
                    {
                        s.ReplaceSelection(vm, container, index);
                    }
                    else
                    {
                        s.AddSelection(vm, container, index);
                    }
                }
                finally
                {
                    gate.End();
                }

                // Probe P5: a JComboBox briefly reports -1, then the index.
                return Poll(() => s.IsChildSelected(vm, container, index));
            }

            default:
                throw new ActionNotActionableException("unsupported", $"'{request.Kind}' has no semantic Java way.", TimeSpan.Zero, 1);
        }
    }

    /// <summary>
    /// The item of a container by <c>itemText</c> (exact name) or <c>itemNth</c> (1-based over the selectable items): the container's
    /// children; for a combo box the children of the list in its popup.
    /// </summary>
    private static (long Container, int Index, bool ComboBox) ItemOfContainer(JavaActionTarget target, ActionRequest request)
    {
        var s = target.Session;
        var vm = target.VmId;
        if (!s_containers.Contains(target.Role) || !target.Raw.Selection)
        {
            throw new ActionNotActionableException("unsupported", "The element is not a list or combo box with a selection.", TimeSpan.Zero, 1);
        }

        var comboBox = target.Role == "combo-box";
        var list = comboBox ? FindList(target, target.Reference, depth: 0) : target.Reference;
        if (list == 0)
        {
            throw new ActionNotActionableException("notFound", "The combo box has no item list.", TimeSpan.Zero, 0);
        }

        var count = s.Info(vm, list)?.ChildrenCount ?? 0;
        var items = new List<(int Index, string Name, bool Selectable)>();
        for (var i = 0; i < Math.Min(count, 10_000); i++)
        {
            var child = s.Child(vm, list, i);
            if (child == 0)
            {
                continue;
            }

            if (s.Info(vm, child) is { } info)
            {
                items.Add((i, info.Name, JavaVocabulary.States(info.StatesEnUs).Contains("selectable")));
            }

            s.Release(vm, child);
        }

        var selectable = items.Any(i => i.Selectable) ? items.Where(i => i.Selectable).ToList() : items;
        var found = request.ItemText is { } text
            ? selectable.FindIndex(i => string.Equals(i.Name, text, StringComparison.Ordinal))
            : request.ItemNth is { } nth && nth >= 1 && nth <= selectable.Count ? nth - 1 : -1;
        if (found < 0)
        {
            throw new ActionNotActionableException("notFound", "The container has no such selectable item.", TimeSpan.Zero, 0);
        }

        return (comboBox ? target.Reference : list, selectable[found].Index, comboBox);
    }

    /// <summary>The container of an item: the combo box above its popup list if there is one, else the parent with a selection.</summary>
    private static (long Container, int Index, bool ComboBox) ContainerOfItem(JavaActionTarget target)
    {
        var s = target.Session;
        var vm = target.VmId;
        var index = target.Raw.IndexInParent;
        var parent = s.Parent(vm, target.Reference);
        if (parent == 0 || index < 0 || s.Info(vm, parent) is not { } parentInfo)
        {
            throw new ActionNotActionableException("unsupported", "The item has no container.", TimeSpan.Zero, 1);
        }

        var current = parent;
        for (var depth = 0; depth < 5; depth++)
        {
            current = s.Parent(vm, current);
            if (current == 0 || s.Info(vm, current) is not { } info)
            {
                break;
            }

            if (JavaVocabulary.RoleName(info.RoleEnUs) == "combo-box" && info.Selection)
            {
                return (current, index, true);
            }
        }

        return parentInfo.Selection
            ? (parent, index, false)
            : throw new ActionNotActionableException("unsupported", "The item's container has no selection.", TimeSpan.Zero, 1);
    }

    private static long FindList(JavaActionTarget target, long reference, int depth)
    {
        var s = target.Session;
        var vm = target.VmId;
        if (depth > 6 || s.Info(vm, reference) is not { } info)
        {
            return 0;
        }

        for (var i = 0; i < Math.Min(info.ChildrenCount, 16); i++)
        {
            var child = s.Child(vm, reference, i);
            if (child == 0)
            {
                continue;
            }

            if (s.Info(vm, child) is { } childInfo && JavaVocabulary.RoleName(childInfo.RoleEnUs) == "list")
            {
                return child; // transient: released with the session
            }

            var found = FindList(target, child, depth + 1);
            if (found != 0)
            {
                return found;
            }

            s.Release(vm, child);
        }

        return 0;
    }

    /// <summary>The single mutating call between <see cref="DispatchGate.Begin"/> and <see cref="DispatchGate.End"/>.</summary>
    private static bool Dispatch(DispatchGate gate, Func<bool> call)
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

    /// <summary>Polls a check until it holds or <see cref="s_settle"/> passed; <c>null</c> from the check = not verifiable.</summary>
    private static JavaVerification Poll(Func<bool?> check)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            switch (check())
            {
                case null:
                    return JavaVerification.None;
                case true:
                    return JavaVerification.Passed;
            }

            if (watch.Elapsed >= s_settle)
            {
                return JavaVerification.Failed;
            }

            Thread.Sleep(40);
        }
    }
}
