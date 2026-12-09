using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using Uix.Core.Drivers;
using Uix.Core.Snapshots;

namespace Uix.Driver.Uia;

/// <summary>Snapshot of a subtree for <c>page.snapshot</c> (S26, SPEC-PHASE5 §5).</summary>
public sealed partial class UiaDriver
{
    /// <summary>Upper bound of raw nodes per snapshot: protects the daemon against huge trees (the result is then marked incomplete).</summary>
    public const int MaxSnapshotElements = 20000;

    /// <summary>
    /// The element and its Control-View subtree with the states a snapshot shows. Live reads follow only where the cache cannot help:
    /// the label of an unnamed interactive element, and the value of editable fields that are not password fields (<c>IsPassword</c>
    /// fields are never read, invariant 19). Below the desktop root only the top-level windows are read (one subtree over all
    /// applications would wait for every hung one). Tags are <see cref="UiaNode"/>s.
    /// <para>
    /// With <paramref name="includeOffscreen"/> the whole subtree comes in <b>one</b> cached call (<c>TreeScope.Subtree</c>). Without it
    /// the walk is pruned (<see cref="PrunedSnapshot"/>): the compaction drops offscreen elements with their whole subtree, so neither
    /// they nor their descendants are read with full properties – in a long list only the visible rows cost more than one cached
    /// property. An <c>IsOffscreen</c> tree filter would not do: it would lift visible-looking descendants of offscreen items (WPF
    /// reports the text of a scrolled-away list row as not offscreen); pruning drops them together with their offscreen ancestor,
    /// exactly like the compaction.
    /// </para>
    /// </summary>
    public Task<SnapshotSubtree> GetSnapshotAsync(
        object element, bool includeOffscreen, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        return RunAsync(handle.Lane, ctx =>
        {
            var isDesktop = handle.Lane == Platform.Windows.Threading.WorkerLane.Desktop;
            var pruned = !isDesktop && !includeOffscreen;
            var scope = isDesktop ? TreeScope.Element | TreeScope.Children
                : pruned ? TreeScope.Element
                : TreeScope.Element | TreeScope.Subtree;
            using (ctx.SnapshotCache(scope).Activate())
            {
                var root = UiaContext.Refresh(handle.Element);
                var pid = root.Properties.ProcessId.ValueOrDefault;
                if (ctx.IsHigherIntegrity(pid) && !ctx.IsRoot(root.Properties.RuntimeId.ValueOrDefault))
                {
                    throw new ElementAccessDeniedException(UiaErrors.ElevatedHint);
                }

                var count = 0;
                var incomplete = false;
                var result = pruned
                    ? PrunedSnapshot(ctx, root, ref count, ref incomplete, cancellationToken)
                    : Snapshot(ctx, root, ref count, ref incomplete, cancellationToken);
                return new SnapshotSubtree(result, incomplete, Shallow: isDesktop);
            }
        }, timeout, cancellationToken);
    }

    /// <summary>
    /// Pruned walk without offscreen content (two cached calls per element that stays): the children of an element with nothing but
    /// <c>IsOffscreen</c> (<see cref="UiaContext.SnapshotChildrenProbe"/>), then each child that is not offscreen with the full
    /// snapshot properties (<see cref="UiaContext.SnapshotCache"/> with <c>TreeScope.Element</c>). Offscreen children are left out with
    /// their subtree (the compaction would drop them); a child that vanished between the two calls is skipped, like a removed element.
    /// Must be called inside an active <see cref="UiaContext.SnapshotCache"/> scope for <c>TreeScope.Element</c>.
    /// </summary>
    private SnapshotElement PrunedSnapshot(UiaContext ctx, AutomationElement root, ref int count, ref bool incomplete, CancellationToken cancellationToken)
    {
        var rootElement = ToSnapshotElement(ctx, root);
        count++;
        var stack = new Stack<(AutomationElement Element, SnapshotElement Snapshot)>();
        stack.Push((root, rootElement));
        while (stack.Count > 0 && !incomplete)
        {
            var (element, snapshot) = stack.Pop();
            AutomationElement[] children;
            cancellationToken.ThrowIfCancellationRequested();
            using (ctx.SnapshotChildrenProbe.Activate())
            {
                if (TryRefresh(element) is not { } probed)
                {
                    continue; // removed after it was read: shown without children
                }

                children = probed.CachedChildren ?? [];
            }

            var converted = new List<(AutomationElement, SnapshotElement)>(children.Length);
            foreach (var child in children)
            {
                if (child.Properties.IsOffscreen.TryGetValue(out var offscreen) && offscreen)
                {
                    continue;
                }

                if (count >= MaxSnapshotElements)
                {
                    incomplete = true;
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (TryRefresh(child) is not { } full)
                {
                    continue;
                }

                var located = ToSnapshotElement(ctx, full);
                if ((located.Tag is UiaNode node && IsExcluded(node.Element)) || located.IsOffscreen)
                {
                    continue; // excluded process, or it went offscreen between the two calls
                }

                count++;
                snapshot.Children.Add(located);
                converted.Add((full, located));
            }

            for (var i = converted.Count - 1; i >= 0; i--)
            {
                stack.Push(converted[i]);
            }
        }

        return rootElement;
    }

    /// <summary>The element re-read with the active cache request; <c>null</c> if it no longer exists (other failures propagate).</summary>
    private static AutomationElement? TryRefresh(AutomationElement element)
    {
        try
        {
            return element.FrameworkAutomationElement.GetUpdatedCache();
        }
        catch (Exception ex) when (UiaErrors.Translate(ex) is ElementStaleException)
        {
            return null;
        }
    }

    private SnapshotElement Snapshot(UiaContext ctx, AutomationElement root, ref int count, ref bool incomplete, CancellationToken cancellationToken)
    {
        var rootElement = ToSnapshotElement(ctx, root);
        count++;
        var stack = new Stack<(AutomationElement Element, SnapshotElement Snapshot)>();
        stack.Push((root, rootElement));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (element, snapshot) = stack.Pop();
            var children = element.CachedChildren ?? [];
            var converted = new List<(AutomationElement, SnapshotElement)>(children.Length);
            foreach (var child in children)
            {
                if (count >= MaxSnapshotElements)
                {
                    incomplete = true;
                    break;
                }

                var located = ToSnapshotElement(ctx, child);
                if (located.Tag is UiaNode node && IsExcluded(node.Element))
                {
                    continue;
                }

                count++;
                snapshot.Children.Add(located);
                converted.Add((child, located));
            }

            for (var i = converted.Count - 1; i >= 0; i--)
            {
                stack.Push(converted[i]);
            }
        }

        return rootElement;
    }

    /// <summary>Must be called inside an active <see cref="UiaContext.SnapshotCache"/> scope.</summary>
    private static SnapshotElement ToSnapshotElement(UiaContext ctx, AutomationElement element)
    {
        var located = Describe(ctx, element);
        var info = located.Info;
        var library = ctx.Automation.PropertyLibrary;
        var raw = element.FrameworkAutomationElement;
        var interactive = UiaVocabulary.Instance.IsInteractiveRole(info.Role);

        var states = info.IsOffscreen ? SnapshotStates.Offscreen : SnapshotStates.None;
        if (ReadBool(raw, library.Element.IsEnabled) == false)
        {
            states |= SnapshotStates.Disabled;
        }

        if (ReadBool(raw, library.Element.HasKeyboardFocus) == true)
        {
            states |= SnapshotStates.Focused;
        }

        var password = ReadBool(raw, library.Element.IsPassword) == true;
        if (password)
        {
            states |= SnapshotStates.Password;
        }

        if (ReadBool(raw, library.PatternAvailability.IsTogglePatternAvailable) == true && ReadInt(raw, library.Toggle.ToggleState) == 1)
        {
            states |= SnapshotStates.Checked;
        }

        if (ReadBool(raw, library.PatternAvailability.IsSelectionItemPatternAvailable) == true && ReadBool(raw, library.SelectionItem.IsSelected) == true)
        {
            states |= SnapshotStates.Selected;
        }

        if (ReadBool(raw, library.PatternAvailability.IsExpandCollapsePatternAvailable) == true)
        {
            states |= ReadInt(raw, library.ExpandCollapse.ExpandCollapseState) switch
            {
                0 => SnapshotStates.Collapsed,
                1 or 2 => SnapshotStates.Expanded,
                _ => SnapshotStates.None,
            };
        }

        string? value = null;
        if (ReadBool(raw, library.PatternAvailability.IsValuePatternAvailable) == true)
        {
            if (ReadBool(raw, library.Value.IsReadOnly) == true)
            {
                if (interactive && info.Role is "edit" or "document" or "combobox")
                {
                    states |= SnapshotStates.ReadOnly;
                }
            }
            else if (!password && interactive)
            {
                value = ReadValue(element);
            }
        }

        // Labels cost a live round trip each: only for interactive elements that have no name of their own.
        var label = interactive && info.Name is null ? ReadLabel(element) : null;
        return new SnapshotElement
        {
            Tech = TechName,
            Role = info.Role,
            Name = info.Name,
            Value = value,
            LabeledBy = label,
            Process = info.ProcessName,
            ProcessId = info.ProcessId,
            Bounds = info.Bounds is { } b ? new NodeBounds(b.X, b.Y, b.Width, b.Height) : null,
            States = states,
            IsInteractive = interactive,
            Tag = new UiaNode(located),
        };
    }

    /// <summary>The live value of an editable, non-password field (its <c>IsPassword</c> is checked by the caller and again here).</summary>
    private static string? ReadValue(AutomationElement element)
    {
        try
        {
            using var live = FlaUI.Core.CacheRequest.ForceNoCache();
            if (element.Properties.IsPassword.TryGetValue(out var secret) && secret)
            {
                return null;
            }

            return element.Patterns.Value.TryGetPattern(out var pattern) ? NullIfEmpty(pattern.Value.ValueOrDefault) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // gone or not readable: the snapshot shows the field without a value
        }
    }

    private static bool? ReadBool(FlaUI.Core.FrameworkAutomationElementBase element, PropertyId id) =>
        id != PropertyId.NotSupportedByFramework && TryRead(element, id, out var value) && value is bool b ? b : null;

    private static int? ReadInt(FlaUI.Core.FrameworkAutomationElementBase element, PropertyId id)
    {
        if (id == PropertyId.NotSupportedByFramework || !TryRead(element, id, out var value) || value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
