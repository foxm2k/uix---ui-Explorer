using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Java.Jab;

namespace Uix.Driver.Java;

/// <summary>
/// The work of the Java driver on the bridge's call thread (<see cref="JabSession"/>): reading, children, paths, hit tests and
/// searches. Every reference these methods get is transient (released with the session) unless the object table adopts it; a
/// canonical object's reference is only used while it is not released, which the table guarantees on this thread.
/// </summary>
public sealed partial class JavaDriver
{
    private JavaNode? EntryRoot(JabSession s, JavaWindowFacts window)
    {
        if (!s.IsJavaWindow(window.Handle) || s.ContextFromHwnd(window.Handle) is not var (vm, context) ||
            s.Info(vm, context) is not { } raw)
        {
            return null;
        }

        return MakeNode(s, vm, window.Handle, "", raw, context, virtualName: false);
    }

    private IReadOnlyList<JavaNode> Children(JabSession s, JavaHandle handle)
    {
        var (vm, reference, known) = Resolve(handle);
        var info = s.Info(vm, reference) ?? throw Gone(handle);
        CheckAttached(handle, known, info);
        var result = new List<JavaNode>();
        for (var i = 0; i < Math.Min(info.ChildrenCount, Options.MaxChildren); i++)
        {
            var child = s.Child(vm, reference, i);
            if (child == 0)
            {
                continue;
            }

            if (s.Info(vm, child) is { } raw)
            {
                result.Add(MakeNode(s, vm, known.Window, ChildKey(known.PathKey, raw.IndexInParent, i), raw, child, virtualName: false));
            }

            s.Release(vm, child); // no-op if the table adopted it
        }

        return result;
    }

    private JavaNode Describe(JabSession s, JavaHandle handle)
    {
        var (vm, reference, known) = Resolve(handle);
        var raw = s.Info(vm, reference) ?? throw Gone(handle);
        CheckAttached(handle, known, raw);
        var info = ReadInfo(s, vm, reference, known.Window, known.PathKey, raw, virtualName: true);
        return new JavaNode(info, new JavaHandle(_table, known, info.ProcessId));
    }

    private IReadOnlyList<JavaProperty> Properties(JabSession s, JavaHandle handle)
    {
        var node = Describe(s, handle);
        var info = node.Info!;
        var calibration = _calibrations.TryGetValue(info.Window, out var c) ? c.Calibration : JavaCalibration.Identity;
        var version = s.Version(info.VmId);
        var interfaces = new[] { ("component", info.Component), ("action", info.Action), ("selection", info.Selection), ("text", info.Text) }
            .Where(i => i.Item2).Select(i => i.Item1);
        var result = new List<JavaProperty>
        {
            new("Tech", TechName, JavaPropertyKind.String),
            new("Role", info.Role, JavaPropertyKind.String),
            new("Name", info.Name, JavaPropertyKind.String),
            new("Description", info.Description, JavaPropertyKind.String),
            new("VirtualName", info.VirtualName, JavaPropertyKind.String),
            new("LocalizedRole", info.LocalizedRole, JavaPropertyKind.String),
            new("States", info.States, JavaPropertyKind.String),
            new("LocalizedStates", info.LocalizedStates, JavaPropertyKind.String),
            new("IsOffscreen", node.IsOffscreen ? "true" : "false", JavaPropertyKind.Bool),
            new("BoundingRectangle", info.Bounds?.ToString(), JavaPropertyKind.Rect),
            new("ReportedBounds", info.ReportedBounds.ToString(), JavaPropertyKind.Rect),
            new("Calibration", calibration.IsIdentity ? "identity (physical pixels)" : string.Create(CultureInfo.InvariantCulture, $"scale {calibration.Scale:0.###}"), JavaPropertyKind.String),
            new("IndexInParent", Int(info.IndexInParent), JavaPropertyKind.Int),
            new("ChildCount", Int(info.ChildCount), JavaPropertyKind.Int),
            new("Interfaces", string.Join(", ", interfaces), JavaPropertyKind.String),
            new("VmId", Int(info.VmId), JavaPropertyKind.Int),
            new("Window", $"0x{info.Window:X}", JavaPropertyKind.String),
            new("Path", info.PathKey.Length == 0 ? "(root)" : info.PathKey, JavaPropertyKind.String),
            new("Identity", node.Identity, JavaPropertyKind.String),
            new("ProcessId", Int(info.ProcessId), JavaPropertyKind.Int),
            new("Process", info.ProcessName, JavaPropertyKind.String),
        };
        if (version is not null)
        {
            result.Add(new("JavaVersion", version.VmVersion, JavaPropertyKind.String));
            result.Add(new("AccessBridgeVersion", version.BridgeJavaDllVersion, JavaPropertyKind.String));
        }

        return result;
    }

    /// <summary>Root, root context of the top-level window, …, element (walking up the parents; keys from <c>indexInParent</c>).</summary>
    private IReadOnlyList<JavaNode> PathOf(JabSession s, JavaHandle handle)
    {
        var (vm, reference, known) = Resolve(handle);
        var raw = s.Info(vm, reference) ?? throw Gone(handle);
        var chain = Ancestors(s, vm, reference, raw);
        var top = chain[^1];
        var window = top.Reference == reference ? known.Window : s.HwndOf(vm, top.Reference);
        if (window == 0 || (chain.Count == 1 && known.PathKey.Length > 0))
        {
            throw Gone(handle); // detached from its window (removed component)
        }

        var result = new List<JavaNode>(chain.Count + 1) { Root };
        var key = "";
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var (link, info) = chain[i];
            key = i == chain.Count - 1 ? "" : ChildKey(key, info.IndexInParent, 0);
            result.Add(i == 0
                ? new JavaNode(ReadInfo(s, vm, reference, window, key, info, virtualName: true), new JavaHandle(_table, known, _host.Describe(window)?.ProcessId ?? handle.ProcessId))
                : MakeNode(s, vm, window, key, info, link, virtualName: false));
        }

        return result;
    }

    private JavaNode? HitTest(JabSession s, JavaWindowFacts window, int x, int y)
    {
        if (!s.IsJavaWindow(window.Handle) || s.ContextFromHwnd(window.Handle) is not var (vm, root) || s.Info(vm, root) is not { } rootRaw)
        {
            return null;
        }

        var calibration = Calibrate(window, rootRaw);
        var (current, raw) = (root, rootRaw);

        // getAccessibleContextAt: for windows the JVM did not register with the bridge (Swing) it asks the AWT event queue monitor,
        // which only knows points the mouse has been at in that JVM – fine while the picker hovers, nothing for a cold fromPoint. Its
        // answer is taken only when it is deeper and really contains the point; otherwise the driver descends itself (below).
        var (jx, jy) = calibration.FromPhysical(x, y);
        var at = s.At(vm, root, jx, jy);
        if (at != 0 && !s.IsSame(vm, at, root) && s.Info(vm, at) is { } atRaw && Contains(calibration, atRaw, x, y))
        {
            (current, raw) = (at, atRaw);
        }

        // Descend like Container.getComponentAt: the first showing child whose (physical) rectangle contains the point. A child that
        // does not contain it may still have one that does (a page tab is only its header, its page lies below): one level of
        // look-ahead over showing grandchildren.
        for (var depth = 0; depth < Options.MaxDepth; depth++)
        {
            if (HitChild(s, vm, current, raw, calibration, x, y) is var (hit, hitRaw))
            {
                (current, raw) = (hit, hitRaw);
                continue;
            }

            var found = false;
            for (var i = 0; i < Math.Min(raw.ChildrenCount, Options.MaxHitTestChildren) && !found; i++)
            {
                var child = s.Child(vm, current, i);
                if (child == 0)
                {
                    continue;
                }

                if (s.Info(vm, child) is { ChildrenCount: > 0 } middle && HitChild(s, vm, child, middle, calibration, x, y) is var (grandchild, grandRaw))
                {
                    (current, raw, found) = (grandchild, grandRaw, true);
                }

                s.Release(vm, child);
            }

            if (!found)
            {
                break;
            }
        }

        if (current == root)
        {
            return MakeNode(s, vm, window.Handle, "", rootRaw, root, virtualName: false);
        }

        // Keys come from the walk up the parents, like PathOf; a popup's chain ends in the window that owns it (its invoker).
        var chain = Ancestors(s, vm, current, raw);
        var top = s.HwndOf(vm, chain[^1].Reference) is var owner and not 0 ? owner : window.Handle;
        var key = "";
        for (var i = chain.Count - 2; i >= 0; i--)
        {
            key = ChildKey(key, chain[i].Info.IndexInParent, 0);
        }

        return MakeNode(s, vm, top, key, raw, current, virtualName: false);
    }

    private FindResult Find(JabSession s, JavaHandle context, Segment segment, Combinator combinator, bool virtualName)
    {
        if (context.Object is not { } known)
        {
            return FindResult.Empty;
        }

        if (known.Released)
        {
            // A context from an earlier segment that was released meanwhile (long search, object cap): say so instead of a silent
            // "no match" (PartialResult).
            return new FindResult([], [$"java: the context {known.Identity} was released during the search; run the selector again"], []);
        }

        _table.Touch(known);
        if (_host.Describe(known.Window) is null || s.Info(known.VmId, known.Reference) is not { } info || (known.PathKey.Length > 0 && info.IndexInParent < 0))
        {
            return FindResult.Empty; // window closed or component removed: no candidates
        }

        var walker = new Walker(this, s, segment, combinator == Combinator.Descendant, virtualName, known.VmId, known.Window);
        walker.Visit(known.Reference, known.PathKey, info.ChildrenCount, 0, -1);
        return walker.Result();
    }

    // ---- Helpers (call thread) ----

    /// <summary>The first showing child of <paramref name="parent"/> that contains the point (other child references released).</summary>
    private (long Reference, JabContextInfo Info)? HitChild(
        JabSession s, int vm, long parent, JabContextInfo parentInfo, JavaCalibration calibration, int x, int y)
    {
        for (var i = 0; i < Math.Min(parentInfo.ChildrenCount, Options.MaxHitTestChildren); i++)
        {
            var child = s.Child(vm, parent, i);
            if (child == 0)
            {
                continue;
            }

            if (s.Info(vm, child) is { } info && Contains(calibration, info, x, y))
            {
                return (child, info);
            }

            s.Release(vm, child);
        }

        return null;
    }

    /// <summary>A showing element whose physical rectangle contains the point.</summary>
    private static bool Contains(JavaCalibration calibration, JabContextInfo info, int x, int y) =>
        info.Width > 0 && info.Height > 0 && JavaVocabulary.States(info.StatesEnUs).Contains("showing") &&
        calibration.ToPhysical(info.X, info.Y, info.Width, info.Height) is var b && x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom;

    /// <summary>The element and its parents up to the top-level context (inclusive), element first.</summary>
    private List<(long Reference, JabContextInfo Info)> Ancestors(JabSession s, int vm, long reference, JabContextInfo info)
    {
        var chain = new List<(long, JabContextInfo)> { (reference, info) };
        var current = reference;
        for (var depth = 0; depth < Options.MaxDepth; depth++)
        {
            var parent = s.Parent(vm, current);
            if (parent == 0 || s.Info(vm, parent) is not { } parentInfo)
            {
                break;
            }

            chain.Add((parent, parentInfo));
            current = parent;
        }

        return chain;
    }

    private JavaNode MakeNode(JabSession s, int vm, long window, string pathKey, JabContextInfo raw, long reference, bool virtualName)
    {
        var info = ReadInfo(s, vm, reference, window, pathKey, raw, virtualName);
        var known = _table.Canonicalize(s, vm, window, pathKey, info.Role, raw.Name, raw.IndexInParent, reference);
        return new JavaNode(info, new JavaHandle(_table, known, info.ProcessId));
    }

    private JavaElementInfo ReadInfo(JabSession s, int vm, long reference, long window, string pathKey, JabContextInfo raw, bool virtualName)
    {
        var facts = _host.Describe(window);
        var calibration = pathKey.Length == 0 && facts is not null ? Calibrate(facts, raw) : CalibrationOf(s, vm, window, facts);
        var reported = new NodeBounds(raw.X, raw.Y, raw.Width, raw.Height);
        NodeBounds? bounds = raw.Width > 0 && raw.Height > 0 ? calibration.ToPhysical(raw.X, raw.Y, raw.Width, raw.Height) : null;
        var pid = facts?.ProcessId ?? 0;
        return new JavaElementInfo(
            vm, window, pathKey, pid, pid == 0 ? null : _host.ProcessName(pid), JavaVocabulary.RoleName(raw.RoleEnUs), Text(raw.Name),
            Text(raw.Description), virtualName ? Text(s.VirtualName(vm, reference)) : null, raw.Role, raw.StatesEnUs, raw.States,
            raw.IndexInParent, raw.ChildrenCount, bounds, reported, raw.Component, raw.Action, raw.Selection, raw.Text);
    }

    /// <summary>Calibration from a freshly read root context (stored for the window).</summary>
    private JavaCalibration Calibrate(JavaWindowFacts window, JabContextInfo root)
    {
        var calibration = JavaCalibration.From(new NodeBounds(root.X, root.Y, root.Width, root.Height), window.Rect);
        _calibrations[window.Handle] = (window.ProcessId, calibration);
        if (_calibrations.Count > 256)
        {
            foreach (var stale in _calibrations.Keys.Where(w => _host.Describe(w) is null).ToArray())
            {
                _calibrations.Remove(stale);
            }
        }

        return calibration;
    }

    /// <summary>The stored calibration of a window; a scaled one is redone when the window moved or was resized.</summary>
    private JavaCalibration CalibrationOf(JabSession s, int vm, long window, JavaWindowFacts? facts)
    {
        if (facts is null)
        {
            return JavaCalibration.Identity;
        }

        if (_calibrations.TryGetValue(window, out var stored) && stored.ProcessId == facts.ProcessId &&
            (stored.Calibration.IsIdentity || stored.Calibration.WindowRect == facts.Rect))
        {
            return stored.Calibration;
        }

        if (s.ContextFromHwnd(window) is var (rootVm, root) && rootVm == vm && s.Info(vm, root) is { } rootInfo)
        {
            var calibration = Calibrate(facts, rootInfo);
            s.Release(vm, root);
            return calibration;
        }

        return JavaCalibration.Identity;
    }

    private (int Vm, long Reference, JavaObject Known) Resolve(JavaHandle handle)
    {
        var known = handle.Object ?? throw new ArgumentException("The driver root has no Java object.", nameof(handle));
        if (known.Released)
        {
            throw new ElementStaleException("The Java element was released (no longer registered). Query the tree again.");
        }

        _table.Touch(known);
        return (known.VmId, known.Reference, known);
    }

    /// <summary>
    /// An element is gone when its window is closed (a disposed <c>JFrame</c>'s components live on in the JVM) or, below the root, when
    /// it was removed from its container (it keeps its object but has no parent any more, <c>indexInParent</c> −1).
    /// </summary>
    private void CheckAttached(JavaHandle handle, JavaObject known, JabContextInfo info)
    {
        if (_host.Describe(known.Window) is null || (known.PathKey.Length > 0 && info.IndexInParent < 0))
        {
            throw Gone(handle);
        }
    }

    private static ElementStaleException Gone(JavaHandle handle) =>
        new($"The Java element {handle.Identity} no longer exists (removed, window closed or JVM ended). Query the tree again.");

    /// <summary>Path key of a child: its <c>indexInParent</c> (what a walk up the parents sees), else its position.</summary>
    private static string ChildKey(string parentKey, int indexInParent, int position)
    {
        var index = (indexInParent >= 0 ? indexInParent : position).ToString(CultureInfo.InvariantCulture);
        return parentKey.Length == 0 ? index : parentKey + "/" + index;
    }

    private static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Depth-first search below one context (document order), role pre-filtered; the engine re-checks the filters.</summary>
    private sealed class Walker(JavaDriver driver, JabSession session, Segment segment, bool descendant, bool virtualName, int vm, long window)
    {
        private readonly List<INode> _candidates = [];
        private readonly List<int> _containers = [];
        private readonly List<string> _skipped = [];
        private int _budget = driver.Options.MaxNodes;

        public FindResult Result() => new(_candidates, _skipped, _containers);

        public void Visit(long parent, string parentKey, int childCount, int depth, int container)
        {
            for (var i = 0; i < Math.Min(childCount, driver.Options.MaxChildren); i++)
            {
                if (_budget-- <= 0)
                {
                    if (_skipped.Count == 0)
                    {
                        _skipped.Add($"java: search stopped after {driver.Options.MaxNodes} elements in window 0x{window:X}");
                    }

                    return;
                }

                var child = session.Child(vm, parent, i);
                if (child == 0)
                {
                    continue;
                }

                if (session.Info(vm, child) is { } raw)
                {
                    var key = ChildKey(parentKey, raw.IndexInParent, i);
                    var index = container;
                    if (segment.Role == Segment.AnyRole || string.Equals(JavaVocabulary.RoleName(raw.RoleEnUs), segment.Role, StringComparison.OrdinalIgnoreCase))
                    {
                        _candidates.Add(driver.MakeNode(session, vm, window, key, raw, child, virtualName));
                        _containers.Add(container);
                        index = _candidates.Count - 1;
                    }

                    if (descendant && depth + 1 < driver.Options.MaxDepth && raw.ChildrenCount > 0)
                    {
                        Visit(child, key, raw.ChildrenCount, depth + 1, index);
                    }
                }

                session.Release(vm, child); // no-op if the table adopted it
            }
        }
    }
}
