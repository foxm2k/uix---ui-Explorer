using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Msaa.Interop;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa;

/// <summary>The work of <see cref="MsaaDriver"/> on its STA lanes: raw <c>IAccessible</c> pointers, never used off the lane thread.</summary>
public sealed unsafe partial class MsaaDriver
{
    // ---- Work on the lane (STA thread of the element's process) ----

    private MsaaNode EntryRoot(MsaaCall call, long window)
    {
        var path = MsaaPath.ClientOf(window);
        var root = Own(call, FromWindow(window, MsaaRootKind.Client));
        var info = ReadInfo(call, root, 0, path, null) ?? throw new ElementStaleException("The window's client object is gone.");
        return MakeNode(info);
    }

    private FindResult SearchWindow(MsaaCall call, long window, Segment segment)
    {
        var root = Own(call, FromWindow(window, MsaaRootKind.Client));
        var walker = new Walker(this, call, segment, descendant: true);
        walker.Visit(root, MsaaPath.ClientOf(window), MsaaPath.ClientOf(window).Key, 0, -1);
        return walker.Result();
    }

    private FindResult Find(MsaaCall call, MsaaHandle handle, Segment segment, Combinator combinator)
    {
        var obj = Acquire(call, handle, bind: false);
        if (handle.Path!.IsSimple)
        {
            return FindResult.Empty; // simple elements have no children
        }

        var walker = new Walker(this, call, segment, combinator == Combinator.Descendant);
        walker.Visit(obj, handle.Path, handle.Identity, 0, -1);
        return walker.Result();
    }

    private IReadOnlyList<MsaaNode> Children(MsaaCall call, MsaaHandle handle)
    {
        var obj = Acquire(call, handle, bind: true);
        var path = handle.Path!;
        if (path.IsSimple)
        {
            return [];
        }

        var hr = AccessibleCalls.GetChildren(obj, Options.MaxChildren, out var children);
        if (hr < 0)
        {
            throw Gone(call, handle, hr);
        }

        var result = new List<MsaaNode>(children.Count);
        try
        {
            for (var i = 0; i < children.Count; i++)
            {
                call.ThrowIfCancelled();
                var child = children[i];
                var info = child.Object is not null
                    ? ReadChildObject(call, child.Object, path, i)
                    : ReadInfo(call, obj, child.ChildId, path.Simple(child.ChildId), handle.Identity);
                if (info is not null)
                {
                    result.Add(MakeNode(info));
                }
            }
        }
        finally
        {
            ReleaseObjects(children);
        }

        return result;
    }

    private (MsaaElementInfo Info, nint Object) Describe(MsaaCall call, MsaaHandle handle, bool bind)
    {
        var obj = Acquire(call, handle, bind);
        var path = handle.Path!;
        var info = ReadInfo(call, obj, path.ChildId, path, path.IsSimple ? ParentIdentity(handle) : null);
        if (info is null)
        {
            throw Gone(call, handle, unchecked((int)0x80004005));
        }

        if (info.Identity != handle.Identity || !string.Equals(info.Role, handle.Role, StringComparison.Ordinal))
        {
            handle.Unbind(call.Context);
            throw new ElementStaleException("The MSAA element was replaced by another one at its place. Query the tree again.");
        }

        return (info, (nint)obj);
    }

    private IReadOnlyList<MsaaProperty> Properties(MsaaCall call, MsaaHandle handle)
    {
        var (info, pointer) = Describe(call, handle, bind: true);
        var obj = (IAccessible*)pointer;
        var childId = info.Path.ChildId;
        AccessibleCalls.GetHelp(obj, childId, out var help);
        AccessibleCalls.GetKeyboardShortcut(obj, childId, out var shortcut);
        AccessibleCalls.GetDefaultAction(obj, childId, out var action);
        var ia2 = childId == 0 ? AccessibleCalls.ReadIa2(obj) : null;
        var list = new List<MsaaProperty>
        {
            new("Tech", TechName, MsaaPropertyKind.String),
            new("Role", info.Role, MsaaPropertyKind.String),
            new("MsaaRole", info.RoleValue.ToString(CultureInfo.InvariantCulture), MsaaPropertyKind.Int),
            new("Name", info.Name, MsaaPropertyKind.String),
            new("Value", info.Value, MsaaPropertyKind.String),
            new("Description", info.Description, MsaaPropertyKind.String),
            new("Help", help, MsaaPropertyKind.String),
            new("KeyboardShortcut", shortcut, MsaaPropertyKind.String),
            new("DefaultAction", action, MsaaPropertyKind.String),
            new("State", $"0x{info.State:X8}", MsaaPropertyKind.String),
            new("StateNames", MsaaVocabulary.StateNames(info.State), MsaaPropertyKind.String),
            new("ChildId", childId.ToString(CultureInfo.InvariantCulture), MsaaPropertyKind.Int),
            new("ChildCount", info.ChildCount.ToString(CultureInfo.InvariantCulture), MsaaPropertyKind.Int),
            new("BoundingRectangle", info.Bounds?.ToString(), MsaaPropertyKind.Rect),
            new("IsOffscreen", info.IsOffscreen ? "true" : "false", MsaaPropertyKind.Bool),
            new("WindowHandle", $"0x{info.Path.Window:X}", MsaaPropertyKind.String),
            new("WindowClass", info.WindowClass, MsaaPropertyKind.String),
            new("ProcessId", info.ProcessId.ToString(CultureInfo.InvariantCulture), MsaaPropertyKind.Int),
            new("Process", info.ProcessName, MsaaPropertyKind.String),
            new("Path", info.Path.Key, MsaaPropertyKind.String),
            new("IAccessible2", ia2 is not null ? "true" : "false", MsaaPropertyKind.Bool),
        };
        if (ia2 is not null)
        {
            list.Add(new("Ia2Role", ia2.Role is { } r ? $"{MsaaVocabulary.RoleName(r)} ({r})" : null, MsaaPropertyKind.String));
            list.Add(new("Ia2UniqueId", ia2.UniqueId?.ToString(CultureInfo.InvariantCulture), MsaaPropertyKind.Int));
            list.Add(new("Ia2States", $"0x{ia2.States:X8}", MsaaPropertyKind.String));
            list.Add(new("Ia2Attributes", ia2.Attributes, MsaaPropertyKind.String));
            list.AddRange(info.Attributes.Select(a => new MsaaProperty(MsaaVocabulary.AttrPrefix + a.Key, a.Value, MsaaPropertyKind.String)));
        }

        return list;
    }

    /// <summary>Walks the structural path down from the window's root object; the last node is the given handle (verified).</summary>
    private IReadOnlyList<MsaaNode> PathOf(MsaaCall call, MsaaHandle handle, bool bind)
    {
        var path = handle.Path!;
        var current = path with { Steps = "", ChildId = 0 };
        var obj = Own(call, FromWindow(path.Window, path.Root));
        var infos = new List<MsaaElementInfo> { ReadInfo(call, obj, 0, current, null) ?? throw Gone(call, handle, unchecked((int)0x80004005)) };
        foreach (var step in path.StepIndices)
        {
            call.ThrowIfCancelled();
            obj = ChildAt(call, obj, step);
            if (obj is null)
            {
                throw Gone(call, handle, unchecked((int)0x80070057));
            }

            current = current.Child(step);
            infos.Add(ReadInfo(call, obj, 0, current, null) ?? throw Gone(call, handle, unchecked((int)0x80004005)));
        }

        if (path.IsSimple)
        {
            infos.Add(ReadInfo(call, obj, path.ChildId, path, infos[^1].Identity) ?? throw Gone(call, handle, unchecked((int)0x80070057)));
        }

        infos.InsertRange(0, WindowPrefix(call, path));
        var last = infos[^1];
        if (last.Identity != handle.Identity || !string.Equals(last.Role, handle.Role, StringComparison.Ordinal))
        {
            handle.Unbind(call.Context);
            throw new ElementStaleException("The MSAA element was replaced by another one at its place. Query the tree again.");
        }

        if (bind)
        {
            Bind(call, handle, obj);
        }

        return infos.Take(infos.Count - 1).Select(MakeNode).Prepend(Root).Append(new MsaaNode(last, handle)).ToArray();
    }

    /// <summary>
    /// For an element of a child window (a standard control with its own HWND): the objects from the top-level window's client
    /// object down to the root of the element's own path – each window's client object, then the window object of the next child
    /// window, as the walker meets them. Paths therefore always start at the top-level entry root, which selectors pass through, so
    /// elements of child windows stay addressable by a cross-tech selector (review S16). Empty for top-level windows.
    /// </summary>
    private List<MsaaElementInfo> WindowPrefix(MsaaCall call, MsaaPath path)
    {
        var result = new List<MsaaElementInfo>();
        var hwnd = new Windows.Win32.Foundation.HWND((nint)path.Window);
        var top = Windows.Win32.PInvoke.GetAncestor(hwnd, Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT);
        if (top.IsNull || top == hwnd)
        {
            return result;
        }

        var chain = new List<long>(); // the parent of the element's window … the top-level window
        for (var h = Windows.Win32.PInvoke.GetAncestor(hwnd, Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_PARENT);
             !h.IsNull && chain.Count < Options.MaxDepth;
             h = Windows.Win32.PInvoke.GetAncestor(h, Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_PARENT))
        {
            chain.Add(h);
            if (h == top)
            {
                break;
            }
        }

        chain.Reverse();
        for (var i = 0; i < chain.Count; i++)
        {
            result.Add(RootInfo(call, MsaaPath.ClientOf(chain[i])));
            var next = i + 1 < chain.Count ? chain[i + 1] : path.Window;
            if (i + 1 < chain.Count || path.Root == MsaaRootKind.Client)
            {
                result.Add(RootInfo(call, MsaaPath.WindowObjectOf(next)));
            }
        }

        return result;
    }

    private MsaaElementInfo RootInfo(MsaaCall call, MsaaPath root) =>
        ReadInfo(call, Own(call, FromWindow(root.Window, root.Root)), 0, root, null) ??
        throw new ElementStaleException("A window on the way to the MSAA element is gone. Query the tree again.");

    private MsaaNode? HitTest(MsaaCall call, long window, int x, int y)
    {
        foreach (var kind in s_rootKinds)
        {
            var point = call.ToLogical(window, kind, x, y);
            var hr = AccessibleCalls.FromWindow(window, kind == MsaaRootKind.Client ? MsaaIds.ObjIdClient : MsaaIds.ObjIdWindow, out var root);
            if (hr < 0)
            {
                continue;
            }

            call.Scope.Own(root);
            hr = AccessibleCalls.HitTest(root, point.X, point.Y, out var child, out var childId);
            call.Scope.Own(child);
            if (hr != AccessibleCalls.SOk)
            {
                continue; // outside this root object (e.g. the non-client area for the client)
            }

            var rootPath = kind == MsaaRootKind.Client ? MsaaPath.ClientOf(window) : MsaaPath.WindowObjectOf(window);
            return Descend(call, root, rootPath, point, child, childId);
        }

        return null;
    }

    /// <summary>Follows <c>accHitTest</c> down; every object hit is located among its parent's children to keep the path canonical.</summary>
    private MsaaNode? Descend(MsaaCall call, IAccessible* obj, MsaaPath path, System.Drawing.Point point, IAccessible* child, int childId)
    {
        for (var depth = 0; depth < Options.MaxDepth; depth++)
        {
            call.ThrowIfCancelled();
            if (child is null && childId != 0 && AccessibleCalls.GetChild(obj, childId, out var full) == AccessibleCalls.SOk && full is not null)
            {
                child = call.Scope.Own(full); // a child id that is a full object
                childId = 0;
            }

            if (child is null)
            {
                break; // the object itself (0) or one of its simple elements
            }

            var identity = AccessibleCalls.Identity(child);
            if (identity != 0 && identity == AccessibleCalls.Identity(obj))
            {
                childId = 0;
                break;
            }

            if (LocateChild(call, obj, path, child, identity) is not { } childPath)
            {
                childId = 0;
                break; // not among the parent's children: the parent is the deepest addressable element
            }

            obj = child;
            path = childPath;
            var hr = AccessibleCalls.HitTest(obj, point.X, point.Y, out child, out childId);
            call.Scope.Own(child);
            if (hr != AccessibleCalls.SOk)
            {
                child = null;
                childId = 0;
            }
        }

        var target = childId != 0 ? path.Simple(childId) : path;
        var info = ReadInfo(call, obj, childId, target, childId != 0 ? ObjectIdentity(obj, path) : null);
        return info is null ? null : MakeNode(info);
    }

    /// <summary>
    /// The canonical path of <paramref name="child"/> below <paramref name="obj"/>: by COM identity among the children, else by
    /// role and rectangle (in-process proxies of standard controls create a new object per call), else – for the window and
    /// client objects of another HWND – that window's root path; <c>null</c> if it cannot be addressed.
    /// </summary>
    private MsaaPath? LocateChild(MsaaCall call, IAccessible* obj, MsaaPath path, IAccessible* child, nint identity)
    {
        AccessibleCalls.GetRole(child, 0, out var role, out _);
        if (AccessibleCalls.GetChildren(obj, Options.MaxChildren, out var children) >= 0)
        {
            try
            {
                var index = -1;
                for (var i = 0; i < children.Count && index < 0; i++)
                {
                    if (children[i].Object is not null && identity != 0 && AccessibleCalls.Identity(children[i].Object) == identity)
                    {
                        index = i;
                    }
                }

                if (index < 0 && AccessibleCalls.GetLocation(child, 0, out var l, out var t, out var w, out var h) == AccessibleCalls.SOk)
                {
                    for (var i = 0; i < children.Count; i++)
                    {
                        var candidate = children[i].Object;
                        if (candidate is not null && AccessibleCalls.GetRole(candidate, 0, out var r, out _) >= 0 && r == role &&
                            AccessibleCalls.GetLocation(candidate, 0, out var cl, out var ct, out var cw, out var ch) == AccessibleCalls.SOk &&
                            (cl, ct, cw, ch) == (l, t, w, h))
                        {
                            if (index >= 0)
                            {
                                index = -1; // ambiguous
                                break;
                            }

                            index = i;
                        }
                    }
                }

                if (index >= 0)
                {
                    return Canonical(children[index].Object, path, index, role);
                }
            }
            finally
            {
                ReleaseObjects(children);
            }
        }

        if (role is MsaaVocabulary.RoleWindow or MsaaVocabulary.RoleClient)
        {
            var window = AccessibleCalls.WindowOf(child);
            if (window != 0 && window != path.Window)
            {
                return role == MsaaVocabulary.RoleWindow ? MsaaPath.WindowObjectOf(window) : MsaaPath.ClientOf(window);
            }
        }

        _ = call;
        return null;
    }

    // ---- Resolving handles ----

    /// <summary>
    /// The object of a handle in this apartment: its bound reference, or resolved through its structural path and verified (same
    /// role, same IA2 <c>uniqueID</c>), then bound if <paramref name="bind"/>. A handle bound in another apartment (abandoned
    /// worker, closed lane) is resolved again like that; the old reference is handed back to its own thread.
    /// </summary>
    private IAccessible* Acquire(MsaaCall call, MsaaHandle handle, bool bind)
    {
        var path = handle.Path ?? throw new ArgumentException("The msaa driver root has no object.", nameof(handle));
        if (!WindowIsAlive(path.Window))
        {
            handle.Unbind(call.Context);
            throw new ElementStaleException("The window of the MSAA element was closed. Query the tree again.");
        }

        var bound = handle.BoundIn(call.Context);
        if (bound != 0)
        {
            var kept = call.Context.Get(bound);
            if (kept is not null)
            {
                return kept;
            }
        }

        var obj = ResolvePath(call, path.Object);
        var childId = path.ChildId;
        if (AccessibleCalls.GetRole(obj, childId, out var role, out var text) < 0)
        {
            throw new ElementStaleException("The MSAA element no longer exists. Query the tree again.");
        }

        var ia2 = childId == 0 ? AccessibleCalls.ReadIa2(obj) : null;
        if ((ia2 is not null && (ia2.States & MsaaIds.Ia2StateDefunct) != 0) ||
            (handle.UniqueId is { } unique && ia2?.UniqueId != unique) ||
            !string.Equals(MsaaVocabulary.EffectiveRole(role, text, ia2?.Role), handle.Role, StringComparison.Ordinal))
        {
            throw new ElementStaleException("The MSAA element was replaced by another one at its place. Query the tree again.");
        }

        if (bind)
        {
            Bind(call, handle, obj);
        }

        return obj;
    }

    private static void Bind(MsaaCall call, MsaaHandle handle, IAccessible* obj)
    {
        if (!handle.HasObjectIdentity || handle.IsReleased || handle.BoundIn(call.Context) != 0)
        {
            return;
        }

        var id = call.Context.Track(obj);
        if (!handle.TryBind(call.Context, id))
        {
            call.Context.ReleaseNow(id); // released by the registry meanwhile
        }
    }

    /// <summary>An object path from the window's root object (temporary references, released when the call ends).</summary>
    private IAccessible* ResolvePath(MsaaCall call, MsaaPath objectPath)
    {
        var obj = Own(call, FromWindow(objectPath.Window, objectPath.Root));
        foreach (var step in objectPath.StepIndices)
        {
            call.ThrowIfCancelled();
            obj = ChildAt(call, obj, step);
            if (obj is null)
            {
                throw new ElementStaleException("The MSAA element is no longer at its place. Query the tree again.");
            }
        }

        return obj;
    }

    /// <summary>
    /// The child object at an index of the <b>filtered</b> child list (owned by the call), <c>null</c> if there is none. The whole
    /// list is read: <see cref="AccessibleCalls.GetChildren"/> drops entries that are no element, so an index counts filtered entries
    /// (the same list <c>Children</c> and the walker number; review S16).
    /// </summary>
    private IAccessible* ChildAt(MsaaCall call, IAccessible* obj, int index)
    {
        var hr = AccessibleCalls.GetChildren(obj, Options.MaxChildren, out var children);
        if (hr < 0)
        {
            throw MsaaErrors.ToException(hr, "children");
        }

        IAccessible* result = null;
        for (var i = 0; i < children.Count; i++)
        {
            if (i == index && children[i].Object is not null)
            {
                result = call.Scope.Own(children[i].Object);
            }
            else if (children[i].Object is not null)
            {
                AccessibleCalls.Release(children[i].Object);
            }
        }

        return result;
    }

    private static (long Window, int ObjectId) FromWindow(long window, MsaaRootKind root) =>
        (window, root == MsaaRootKind.Client ? MsaaIds.ObjIdClient : MsaaIds.ObjIdWindow);

    private static IAccessible* Own(MsaaCall call, (long Window, int ObjectId) root)
    {
        var hr = AccessibleCalls.FromWindow(root.Window, root.ObjectId, out var obj);
        if (hr < 0)
        {
            throw WindowIsAlive(root.Window)
                ? MsaaErrors.ToException(hr, $"window 0x{root.Window:X}")
                : new ElementStaleException("The window was closed. Query the tree again.");
        }

        return call.Scope.Own(obj);
    }

    private static bool WindowIsAlive(long window) => Windows.Win32.PInvoke.IsWindow(new Windows.Win32.Foundation.HWND((nint)window));

    /// <summary>A failed read of a handle's element: forget a dead binding and report the element as stale (or access denied).</summary>
    private static Exception Gone(MsaaCall call, MsaaHandle handle, int hr)
    {
        handle.Unbind(call.Context);
        return MsaaErrors.IsAccessDenied(hr) ? MsaaErrors.ToException(hr, handle.Identity) : new ElementStaleException(
            "The MSAA element no longer exists. Query the tree again.");
    }

    private static string ParentIdentity(MsaaHandle handle)
    {
        var hash = handle.Identity.LastIndexOf('#');
        return hash > 0 ? handle.Identity[..hash] : handle.Path!.Object.Key;
    }

    private static void ReleaseObjects(List<AccessibleChild> children)
    {
        foreach (var child in children)
        {
            if (child.Object is not null)
            {
                AccessibleCalls.Release(child.Object);
            }
        }
    }

    // ---- Snapshots ----

    /// <summary>Canonical path of a child object (never crosses a window, see <see cref="MsaaPath"/>).</summary>
    internal static MsaaPath Canonical(IAccessible* child, MsaaPath parent, int index, int role)
    {
        if (role == MsaaVocabulary.RoleWindow)
        {
            var window = AccessibleCalls.WindowOf(child);
            if (window != 0 && window != parent.Window)
            {
                return MsaaPath.WindowObjectOf(window);
            }
        }
        else if (parent.Root == MsaaRootKind.Window && parent.IsRoot && AccessibleCalls.WindowOf(child) == parent.Window && IsClientObject(child, parent.Window, role))
        {
            return MsaaPath.ClientOf(parent.Window);
        }

        return parent.Child(index);
    }

    /// <summary>
    /// Whether a child of a window object is that window's client object (<c>OBJID_CLIENT</c>). Its role is <c>client</c> for most
    /// windows but the control's role for standard controls (a <c>BUTTON</c> window's client is a <c>push-button</c>), and oleacc's
    /// proxies make a new object per call: compared by role and rectangle with the window's own client object. Keeps the path of
    /// such an object the same whether a search, the tree or the hit test (which starts at the control's window) finds it.
    /// </summary>
    private static bool IsClientObject(IAccessible* child, long window, int role)
    {
        if (role == MsaaVocabulary.RoleClient)
        {
            return true;
        }

        if (AccessibleCalls.FromWindow(window, MsaaIds.ObjIdClient, out var client) < 0 || client is null)
        {
            return false;
        }

        try
        {
            return AccessibleCalls.GetRole(client, 0, out var clientRole, out _) >= 0 && clientRole == role &&
                AccessibleCalls.GetLocation(client, 0, out var l, out var t, out var w, out var h) == AccessibleCalls.SOk &&
                AccessibleCalls.GetLocation(child, 0, out var cl, out var ct, out var cw, out var ch) == AccessibleCalls.SOk &&
                (l, t, w, h) == (cl, ct, cw, ch);
        }
        finally
        {
            AccessibleCalls.Release(client);
        }
    }

    /// <summary>SPEC-PHASE3 §3.3: roots by path, objects by IA2 <c>uniqueID</c> within their window, simple elements by parent + child id.</summary>
    internal static string IdentityOf(MsaaPath path, Ia2Info? ia2, string? parentIdentity)
    {
        if (path.IsRoot)
        {
            return path.Key;
        }

        if (path.IsSimple)
        {
            return (parentIdentity ?? path.Object.Key) + "#" + path.ChildId.ToString(CultureInfo.InvariantCulture);
        }

        return ia2?.UniqueId is { } unique
            ? $"w{(ia2.Window != 0 ? ia2.Window : path.Window):X}/ia2:{unique.ToString(CultureInfo.InvariantCulture)}"
            : path.Key;
    }

    private static string ObjectIdentity(IAccessible* obj, MsaaPath path) =>
        path.IsRoot ? path.Key : IdentityOf(path, AccessibleCalls.ReadIa2(obj), null);

    private MsaaElementInfo? ReadChildObject(MsaaCall call, IAccessible* child, MsaaPath parent, int index)
    {
        if (AccessibleCalls.GetRole(child, 0, out var role, out var text) < 0)
        {
            return null;
        }

        return ReadInfo(call, child, 0, Canonical(child, parent, index, role), role, text, null);
    }

    private MsaaElementInfo? ReadInfo(MsaaCall call, IAccessible* obj, int childId, MsaaPath path, string? parentIdentity) =>
        AccessibleCalls.GetRole(obj, childId, out var role, out var text) < 0 ? null : ReadInfo(call, obj, childId, path, role, text, parentIdentity);

    /// <summary>A snapshot of one element; <c>null</c> if it is gone (role unreadable, IA2 defunct).</summary>
    private MsaaElementInfo? ReadInfo(MsaaCall call, IAccessible* obj, int childId, MsaaPath path, int role, string? roleText, string? parentIdentity)
    {
        var ia2 = childId == 0 ? AccessibleCalls.ReadIa2(obj) : null;
        if (ia2 is not null && (ia2.States & MsaaIds.Ia2StateDefunct) != 0)
        {
            return null;
        }

        AccessibleCalls.GetName(obj, childId, out var name);
        AccessibleCalls.GetValue(obj, childId, out var value);
        AccessibleCalls.GetDescription(obj, childId, out var description);
        AccessibleCalls.GetState(obj, childId, out var state);
        NodeBounds? bounds = null;
        if (AccessibleCalls.GetLocation(obj, childId, out var left, out var top, out var width, out var height) == AccessibleCalls.SOk)
        {
            var topLeft = call.ToPhysical(path.Window, path.Root, left, top);
            var bottomRight = call.ToPhysical(path.Window, path.Root, left + width, top + height);
            bounds = new NodeBounds(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);
        }

        var count = 0;
        if (childId == 0 && AccessibleCalls.GetChildCount(obj, out var children) >= 0)
        {
            count = children;
        }

        var (processId, className) = call.Window(path.Window);
        return new MsaaElementInfo(
            path,
            IdentityOf(path, ia2, parentIdentity),
            processId,
            ProcessName(processId),
            className,
            MsaaVocabulary.EffectiveRole(role, roleText, ia2?.Role),
            role,
            name,
            value,
            description,
            state,
            bounds,
            count,
            ia2?.UniqueId,
            ia2?.Role,
            MsaaVocabulary.ParseAttributes(ia2?.Attributes));
    }

    private MsaaNode MakeNode(MsaaElementInfo info) =>
        new(info, new MsaaHandle(this, info.Path, info.Identity, info.ProcessId, info.Role, info.Ia2UniqueId));

    /// <summary>
    /// Depth-first search below one object in document order. Only elements whose role can match are read in full (an IA2-only
    /// role can replace the MSAA role of a full object, so for IA2 roles every object is read); the engine checks every filter.
    /// References are released level by level.
    /// </summary>
    private sealed class Walker(MsaaDriver driver, MsaaCall call, Segment segment, bool descendant)
    {
        private readonly List<INode> _candidates = [];
        private readonly List<int> _containers = [];
        private readonly List<string> _skipped = [];
        private int _budget = driver.Options.MaxNodes;
        private bool _truncated;

        public FindResult Result() => new(_candidates, _skipped, _containers);

        public void Visit(IAccessible* obj, MsaaPath path, string? identity, int depth, int container)
        {
            if (depth >= driver.Options.MaxDepth)
            {
                return;
            }

            var hr = AccessibleCalls.GetChildren(obj, driver.Options.MaxChildren, out var children);
            if (hr < 0)
            {
                if (depth == 0)
                {
                    throw MsaaErrors.ToException(hr, path.Key);
                }

                return; // removed meanwhile
            }

            try
            {
                for (var i = 0; i < children.Count; i++)
                {
                    call.ThrowIfCancelled();
                    if (_budget-- <= 0)
                    {
                        if (!_truncated)
                        {
                            _truncated = true;
                            _skipped.Add($"{path.Key}: search stopped after {driver.Options.MaxNodes} elements (msaa)");
                        }

                        return;
                    }

                    var child = children[i];
                    if (child.Object is not null)
                    {
                        if (AccessibleCalls.GetRole(child.Object, 0, out var role, out var text) < 0)
                        {
                            continue;
                        }

                        var childPath = Canonical(child.Object, path, i, role);
                        var index = -1;
                        string? childIdentity = null;
                        if (MightMatch(role, text, simple: false))
                        {
                            var info = driver.ReadInfo(call, child.Object, 0, childPath, role, text, null);
                            if (info is null)
                            {
                                continue; // defunct
                            }

                            childIdentity = info.Identity;
                            if (Fits(info.Role))
                            {
                                index = Add(info, container);
                            }
                        }

                        if (descendant)
                        {
                            Visit(child.Object, childPath, childIdentity, depth + 1, index >= 0 ? index : container);
                        }
                    }
                    else if (AccessibleCalls.GetRole(obj, child.ChildId, out var role, out var text) >= 0 && MightMatch(role, text, simple: true))
                    {
                        identity ??= ObjectIdentity(obj, path);
                        if (driver.ReadInfo(call, obj, child.ChildId, path.Simple(child.ChildId), role, text, identity) is { } info && Fits(info.Role))
                        {
                            Add(info, container);
                        }
                    }
                }
            }
            finally
            {
                ReleaseObjects(children);
            }
        }

        private int Add(MsaaElementInfo info, int container)
        {
            _candidates.Add(driver.MakeNode(info));
            _containers.Add(container);
            return _candidates.Count - 1;
        }

        private bool MightMatch(int role, string? text, bool simple)
        {
            if (segment.Role == Segment.AnyRole)
            {
                return true;
            }

            var msaaRole = text is not null ? MsaaVocabulary.RoleName(text) : MsaaVocabulary.RoleName(role);
            return string.Equals(msaaRole, segment.Role, StringComparison.OrdinalIgnoreCase) || (!simple && !MsaaVocabulary.IsSystemRole(segment.Role));
        }

        private bool Fits(string role) => segment.Role == Segment.AnyRole || string.Equals(role, segment.Role, StringComparison.OrdinalIgnoreCase);
    }
}
