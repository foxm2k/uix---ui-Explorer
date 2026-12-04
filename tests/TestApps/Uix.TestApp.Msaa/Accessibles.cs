using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Uix.Driver.Msaa.Interop;

namespace Uix.TestApp.Msaa;

/// <summary>
/// A plain MSAA object of the TestApp (no IAccessible2). Its children are full objects (<see cref="Accessible"/>) or simple
/// elements (<see cref="SimpleElement"/>, addressed by child id = index + 1). Coordinates are client pixels of the window.
/// </summary>
[GeneratedComClass]
internal partial class Accessible : IAccessibleCom
{
    protected const int SOk = 0;
    protected const int SFalse = 1;
    protected const int EInvalidArg = unchecked((int)0x80070057);
    protected const int ENotImpl = unchecked((int)0x80004001);
    protected const int DispEMemberNotFound = unchecked((int)0x80020003);

    /// <summary>CO_E_OBJNOTCONNECTED: what a removed object answers (the client still holds its proxy).</summary>
    protected const int ObjectNotConnected = unchecked((int)0x800401FD);

    public const int StateUnavailable = 0x1;
    public const int StateSelected = 0x2;
    public const int StateFocused = 0x4;
    public const int StateChecked = 0x10;
    public const int StateReadOnly = 0x40;
    public const int StateFocusable = 0x100000;
    public const int StateSelectable = 0x200000;
    public const int StateMultiSelectable = 0x1000000;
    public const int StateProtected = 0x20000000;

    protected const int EAccessDenied = unchecked((int)0x80070005);

    protected static readonly StrategyBasedComWrappers Wrappers = new();

    public string Name { get; init; } = "";

    public string? Description { get; init; }

    public string? Help { get; init; }

    public int Role { get; init; }

    public int State { get; set; }

    /// <summary>Overrides the default action name (otherwise push-buttons answer "Drücken").</summary>
    public string? DefaultActionName { get; set; }

    /// <summary>No default action at all: <c>get_accDefaultAction</c> answers nothing, <c>accDoDefaultAction</c> <c>E_NOTIMPL</c> (AK-MS2).</summary>
    public bool NoDefaultAction { get; init; }

    /// <summary>Runs on <c>accDoDefaultAction</c> (S21b, <c>--actions</c>); without it the call is not supported.</summary>
    public Action<Accessible>? OnDefaultAction { get; init; }

    /// <summary>The value (<c>get_accValue</c>); <c>null</c> = none. A protected field never answers it.</summary>
    public string? Value { get; set; }

    /// <summary>Runs on a successful <c>put_accValue</c>; without it the call is not supported.</summary>
    public Action<Accessible>? OnValueChanged { get; init; }

    /// <summary><c>put_accValue</c> answers <c>E_NOTIMPL</c> (a text field that only takes keyboard input).</summary>
    public bool ValueNotImplemented { get; init; }

    /// <summary>Runs after <c>accSelect</c> changed the selection of a simple child (S21b).</summary>
    public Action<Accessible>? OnSelectionChanged { get; init; }

    public (int X, int Y, int W, int H) Rect { get; init; }

    public List<object> Children { get; } = [];

    public Accessible? Parent { get; set; }

    /// <summary>Removed from the tree: every getter answers <see cref="ObjectNotConnected"/>.</summary>
    public bool Defunct { get; set; }

    public void Add(object child)
    {
        Children.Add(child);
        if (child is Accessible accessible)
        {
            accessible.Parent = this;
        }
    }

    public static int ChildId(ComVariant v) => v.VarType == VarEnum.VT_I4 ? v.As<int>() : -1;

    public static nint DispatchOf(object o)
    {
        var unknown = Wrappers.GetOrCreateComInterfaceForObject(o, CreateComInterfaceFlags.None);
        var iid = MsaaIds.IDispatch;
        Marshal.QueryInterface(unknown, in iid, out var dispatch);
        Marshal.Release(unknown);
        return dispatch;
    }

    private SimpleElement? Simple(int id) => id >= 1 && id <= Children.Count ? Children[id - 1] as SimpleElement : null;

    /// <summary>0 = this object, &gt; 0 = a simple element; -1 = invalid.</summary>
    private int Check(ComVariant child)
    {
        var id = ChildId(child);
        return id == 0 || Simple(id) is not null ? id : -1;
    }

    public int GetTypeInfoCount(out uint count)
    {
        count = 0;
        return SOk;
    }

    public int GetTypeInfo(uint index, uint lcid, out nint typeInfo)
    {
        typeInfo = 0;
        return ENotImpl;
    }

    public int GetIDsOfNames(in Guid riid, nint names, uint count, uint lcid, nint dispIds) => ENotImpl;

    public int Invoke(int dispId, in Guid riid, uint lcid, ushort flags, nint dispParams, nint result, nint excepInfo, nint argErr) => ENotImpl;

    public int get_accParent(out nint parent)
    {
        parent = Parent is null || Defunct ? 0 : DispatchOf(Parent);
        return Defunct ? ObjectNotConnected : parent == 0 ? SFalse : SOk;
    }

    public int get_accChildCount(out int count)
    {
        count = Defunct ? 0 : Children.Count;
        return Defunct ? ObjectNotConnected : SOk;
    }

    public int get_accChild(ComVariant child, out nint dispatch)
    {
        dispatch = 0;
        if (Defunct)
        {
            return ObjectNotConnected;
        }

        var id = ChildId(child);
        if (id < 1 || id > Children.Count)
        {
            return EInvalidArg;
        }

        if (Children[id - 1] is Accessible accessible)
        {
            dispatch = DispatchOf(accessible);
            return SOk;
        }

        if (Children[id - 1] is ChildWindow window)
        {
            dispatch = window.WindowObject();
            return dispatch != 0 ? SOk : SFalse;
        }

        return SFalse; // a simple element
    }

    public int get_accName(ComVariant child, out string? name)
    {
        name = null;
        var id = Check(child);
        if (Defunct || id < 0)
        {
            return Defunct ? ObjectNotConnected : EInvalidArg;
        }

        name = id == 0 ? Name : Simple(id)!.Name;
        return SOk;
    }

    public int get_accValue(ComVariant child, out string? value)
    {
        value = null;
        if (Defunct)
        {
            return ObjectNotConnected;
        }

        if (Check(child) != 0)
        {
            return SFalse;
        }

        if ((State & StateProtected) != 0)
        {
            return EAccessDenied; // never hands out the secret
        }

        value = Value;
        return value is null ? SFalse : SOk;
    }

    public int get_accDescription(ComVariant child, out string? description)
    {
        description = Check(child) == 0 ? Description : null;
        return Defunct ? ObjectNotConnected : description is null ? SFalse : SOk;
    }

    public int get_accRole(ComVariant child, out ComVariant role)
    {
        role = default;
        var id = Check(child);
        if (Defunct || id < 0)
        {
            return Defunct ? ObjectNotConnected : EInvalidArg;
        }

        role = ComVariant.Create(id == 0 ? Role : Simple(id)!.Role);
        return SOk;
    }

    public int get_accState(ComVariant child, out ComVariant state)
    {
        state = default;
        var id = Check(child);
        if (Defunct || id < 0)
        {
            return Defunct ? ObjectNotConnected : EInvalidArg;
        }

        state = ComVariant.Create(id == 0 ? State : Simple(id)!.State);
        return SOk;
    }

    public virtual int get_accHelp(ComVariant child, out string? help)
    {
        help = Check(child) == 0 ? Help : null;
        return Defunct ? ObjectNotConnected : help is null ? SFalse : SOk;
    }

    public int get_accHelpTopic(out string? helpFile, ComVariant child, out int topic)
    {
        helpFile = null;
        topic = 0;
        return SFalse;
    }

    public int get_accKeyboardShortcut(ComVariant child, out string? shortcut)
    {
        shortcut = null;
        return SFalse;
    }

    public int get_accFocus(out ComVariant child)
    {
        child = default;
        return SFalse;
    }

    public int get_accSelection(out ComVariant children)
    {
        children = default;
        return SFalse;
    }

    public int get_accDefaultAction(ComVariant child, out string? action)
    {
        action = Check(child) == 0 && !NoDefaultAction ? DefaultActionName ?? (Role == 43 ? "Drücken" : null) : null;
        return action is null ? SFalse : SOk;
    }

    /// <summary>
    /// <c>SELFLAG_TAKEFOCUS</c> (focusable object or simple child), <c>SELFLAG_TAKESELECTION</c>/<c>SELFLAG_ADDSELECTION</c> (selectable
    /// simple children). Not supported for objects without these states.
    /// </summary>
    public int accSelect(int flags, ComVariant child)
    {
        var id = Check(child);
        if (Defunct || id < 0)
        {
            return Defunct ? ObjectNotConnected : EInvalidArg;
        }

        const int takeFocus = 0x1, takeSelection = 0x2, addSelection = 0x8;
        if (id == 0)
        {
            if ((flags & takeFocus) == 0 || (State & StateFocusable) == 0)
            {
                return DispEMemberNotFound;
            }

            Program.FocusOn(this, 0);
            return SOk;
        }

        var item = Simple(id)!;
        if ((flags & (takeSelection | addSelection)) != 0)
        {
            if ((item.State & StateSelectable) == 0)
            {
                return DispEMemberNotFound;
            }

            if ((flags & takeSelection) != 0)
            {
                foreach (var other in Children.OfType<SimpleElement>())
                {
                    other.State &= ~StateSelected;
                }
            }

            item.State |= StateSelected;
        }

        if ((flags & takeFocus) != 0)
        {
            Program.FocusOn(this, id);
        }

        OnSelectionChanged?.Invoke(this);
        return SOk;
    }

    public int accLocation(out int left, out int top, out int width, out int height, ComVariant child)
    {
        left = top = width = height = 0;
        var id = Check(child);
        if (Defunct || id < 0)
        {
            return Defunct ? ObjectNotConnected : EInvalidArg;
        }

        var (x, y, w, h) = id == 0 ? Rect : Simple(id)!.Rect;
        var origin = Program.ClientOrigin();
        (left, top, width, height) = (origin.X + x, origin.Y + y, w, h);
        return SOk;
    }

    public int accNavigate(int direction, ComVariant start, out ComVariant end)
    {
        end = default;
        return SFalse;
    }

    public int accHitTest(int x, int y, out ComVariant child)
    {
        child = default;
        if (Defunct)
        {
            return ObjectNotConnected;
        }

        var origin = Program.ClientOrigin();
        var (cx, cy) = (x - origin.X, y - origin.Y);
        if (!Contains(Rect, cx, cy))
        {
            return SFalse;
        }

        for (var i = 0; i < Children.Count; i++)
        {
            switch (Children[i])
            {
                case Accessible accessible when Contains(accessible.Rect, cx, cy):
                    child = ComVariant.CreateRaw(VarEnum.VT_DISPATCH, DispatchOf(accessible));
                    return SOk;
                case ChildWindow window when Contains(window.Rect, cx, cy) && window.WindowObject() is var dispatch and not 0:
                    child = ComVariant.CreateRaw(VarEnum.VT_DISPATCH, dispatch);
                    return SOk;
                case SimpleElement simple when Contains(simple.Rect, cx, cy):
                    child = ComVariant.Create(i + 1);
                    return SOk;
            }
        }

        child = ComVariant.Create(0);
        return SOk;
    }

    public int accDoDefaultAction(ComVariant child)
    {
        if (Defunct)
        {
            return ObjectNotConnected;
        }

        if (Check(child) != 0 || NoDefaultAction)
        {
            return NoDefaultAction ? ENotImpl : DispEMemberNotFound;
        }

        if (OnDefaultAction is null)
        {
            return DispEMemberNotFound;
        }

        if ((State & StateUnavailable) != 0)
        {
            return unchecked((int)0x80004005); // E_FAIL: disabled
        }

        OnDefaultAction(this);
        return SOk;
    }

    public int put_accName(ComVariant child, string? name) => DispEMemberNotFound;

    public int put_accValue(ComVariant child, string? value)
    {
        if (Defunct)
        {
            return ObjectNotConnected;
        }

        if (Check(child) != 0)
        {
            return DispEMemberNotFound;
        }

        if (ValueNotImplemented)
        {
            return ENotImpl;
        }

        if (OnValueChanged is null || Role != 42 || (State & StateReadOnly) != 0)
        {
            return (State & StateReadOnly) != 0 ? EAccessDenied : DispEMemberNotFound;
        }

        Value = value ?? "";
        OnValueChanged(this);
        return SOk;
    }

    private static bool Contains((int X, int Y, int W, int H) r, int x, int y) => x >= r.X && x < r.X + r.W && y >= r.Y && y < r.Y + r.H;
}

/// <summary>A simple element (child id of its parent, no object of its own); its state changes with selection and focus (S21b).</summary>
internal sealed class SimpleElement(string name, int role, int state, (int X, int Y, int W, int H) rect)
{
    public string Name { get; } = name;

    public int Role { get; } = role;

    public int State { get; set; } = state;

    public (int X, int Y, int W, int H) Rect { get; } = rect;
}

/// <summary>An object with IAccessible2 (reached via <c>IServiceProvider::QueryService</c>): role, uniqueID, object attributes.</summary>
[GeneratedComClass]
internal sealed partial class Accessible2 : Accessible, IAccessible2_2Com, IServiceProviderCom
{
    public const int Ia2StateDefunct = 0x4;

    public string Attributes { get; init; } = "";

    public int UniqueId { get; init; }

    /// <summary>IA2 role; 0 = the MSAA role.</summary>
    public int Ia2Role { get; init; }

    /// <summary>The help getter blocks (watchdog tests: a call that hangs after the window answered <c>WM_NULL</c>).</summary>
    public static volatile bool SlowHelp;

    public static int SlowHelpMilliseconds { get; set; } = 8000;

    public override int get_accHelp(ComVariant child, out string? help)
    {
        if (SlowHelp)
        {
            Thread.Sleep(SlowHelpMilliseconds);
        }

        return base.get_accHelp(child, out help);
    }

    public int QueryService(in Guid service, in Guid riid, out nint obj)
    {
        obj = 0;
        if (service != MsaaIds.IAccessible && service != MsaaIds.IAccessible2)
        {
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        var unknown = Wrappers.GetOrCreateComInterfaceForObject(this, CreateComInterfaceFlags.None);
        var hr = Marshal.QueryInterface(unknown, in riid, out obj);
        Marshal.Release(unknown);
        return hr;
    }

    public int get_nRelations(out int count)
    {
        count = 0;
        return SOk;
    }

    public int get_relation(int index, out nint relation)
    {
        relation = 0;
        return EInvalidArg;
    }

    public int get_relations(int max, nint relations, out int count)
    {
        count = 0;
        return SOk;
    }

    public int role(out int role)
    {
        role = Ia2Role != 0 ? Ia2Role : Role;
        return Defunct ? ObjectNotConnected : SOk;
    }

    public int scrollTo(int scrollType) => ENotImpl;

    public int scrollToPoint(int coordinateType, int x, int y) => ENotImpl;

    public int get_groupPosition(out int level, out int similarItems, out int position)
    {
        level = similarItems = position = 0;
        return SOk;
    }

    public int get_states(out int states)
    {
        states = Defunct ? Ia2StateDefunct : 0;
        return SOk;
    }

    public int get_extendedRole(out string? role)
    {
        role = null;
        return SFalse;
    }

    public int get_localizedExtendedRole(out string? role)
    {
        role = null;
        return SFalse;
    }

    public int get_nExtendedStates(out int count)
    {
        count = 0;
        return SOk;
    }

    public int get_extendedStates(int max, out nint states, out int count)
    {
        states = 0;
        count = 0;
        return SFalse;
    }

    public int get_localizedExtendedStates(int max, out nint states, out int count)
    {
        states = 0;
        count = 0;
        return SFalse;
    }

    public int get_uniqueID(out int id)
    {
        id = UniqueId;
        return Defunct ? ObjectNotConnected : SOk;
    }

    public int get_windowHandle(out nint hwnd)
    {
        hwnd = Program.Window;
        return SOk;
    }

    public int get_indexInParent(out int index)
    {
        index = Parent?.Children.IndexOf(this) ?? -1;
        return SOk;
    }

    public int get_locale(out Ia2Locale locale)
    {
        locale = default;
        return SFalse;
    }

    public int get_attributes(out string? attributes)
    {
        attributes = Attributes;
        return Defunct ? ObjectNotConnected : SOk;
    }

    public int get_attribute(string name, out ComVariant attribute)
    {
        attribute = default;
        return SFalse;
    }

    public int get_accessibleWithCaret(out nint accessible, out int caretOffset)
    {
        accessible = 0;
        caretOffset = -1;
        return SFalse;
    }

    public int get_relationTargetsOfType(string type, int max, out nint targets, out int count)
    {
        targets = 0;
        count = 0;
        return SOk;
    }
}

/// <summary>A child window with its own HWND: its MSAA object is oleacc's window object for it (<c>OBJID_WINDOW</c>).</summary>
internal sealed unsafe record ChildWindow(Windows.Win32.Foundation.HWND Hwnd, (int X, int Y, int W, int H) Rect)
{
    private const int ObjIdWindow = 0;

    /// <summary>A new <c>IDispatch</c> reference to the window object (the caller owns it), 0 if there is none.</summary>
    public nint WindowObject()
    {
        var iid = MsaaIds.IDispatch;
        void* obj;
        return Windows.Win32.PInvoke.AccessibleObjectFromWindow(Hwnd, unchecked((uint)ObjIdWindow), &iid, &obj).Succeeded ? (nint)obj : 0;
    }
}
