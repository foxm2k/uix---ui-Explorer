using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa.Interop;

/// <summary>A failed COM call with its HRESULT (mapped to the driver-neutral exceptions by <see cref="MsaaErrors"/>).</summary>
internal sealed class MsaaComException(string call, int hresult) : Exception($"{call} failed with 0x{hresult:X8}.")
{
    public int HResult32 { get; } = hresult;
}

/// <summary>One child as <c>AccessibleChildren</c> reports it: a full object (owned reference) or a simple element of the parent.</summary>
internal readonly unsafe struct AccessibleChild(IAccessible* obj, int childId)
{
    /// <summary>The child object (the caller owns one reference), or <c>null</c> for a simple element.</summary>
    public IAccessible* Object { get; } = obj;

    /// <summary>The simple element's child id (≠ 0), or 0 for a full object.</summary>
    public int ChildId { get; } = childId;
}

/// <summary>What IA2 adds to an object (absent when the server does not implement IAccessible2).</summary>
internal sealed record Ia2Info(int? Role, int? UniqueId, long Window, string? Attributes, int States);

/// <summary>
/// HRESULT-level calls on raw <c>IAccessible</c> pointers (CsWin32 structs, invoked through their generated vtable so that
/// <c>S_FALSE</c> and error codes need no exceptions). Only getters are called: never <c>accDoDefaultAction</c>,
/// <c>accSelect</c>, <c>put_*</c> (read-only, CLAUDE.md invariant 8). Must run on the STA lane that owns the pointers.
/// </summary>
internal static unsafe class AccessibleCalls
{
    public const int SOk = 0;
    public const int SFalse = 1;

    private static readonly StrategyBasedComWrappers s_wrappers = new();

    public static VARIANT ChildVariant(int childId)
    {
        VARIANT v = default;
        v.Anonymous.Anonymous.vt = VARENUM.VT_I4;
        v.Anonymous.Anonymous.Anonymous.lVal = childId;
        return v;
    }

    private static IAccessible.Vtbl* Vtbl(IAccessible* acc) => *(IAccessible.Vtbl**)acc;

    public static uint AddRef(IAccessible* acc) => Vtbl(acc)->AddRef_2(acc);

    public static uint Release(IAccessible* acc) => Vtbl(acc)->Release_3(acc);

    public static int GetName(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accName_11, out value);

    public static int GetValue(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accValue_12, out value);

    public static int GetDescription(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accDescription_13, out value);

    public static int GetHelp(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accHelp_16, out value);

    public static int GetKeyboardShortcut(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accKeyboardShortcut_18, out value);

    public static int GetDefaultAction(IAccessible* acc, int childId, out string? value) => GetString(acc, childId, Vtbl(acc)->get_accDefaultAction_21, out value);

    /// <summary>Role as number (<c>ROLE_SYSTEM_*</c>) or as text (some servers answer with a BSTR).</summary>
    public static int GetRole(IAccessible* acc, int childId, out int role, out string? text)
    {
        role = 0;
        text = null;
        VARIANT result = default;
        var hr = (int)Vtbl(acc)->get_accRole_14(acc, ChildVariant(childId), &result);
        if (hr >= 0)
        {
            switch (result.Anonymous.Anonymous.vt)
            {
                case VARENUM.VT_I4:
                    role = result.Anonymous.Anonymous.Anonymous.lVal;
                    break;
                case VARENUM.VT_BSTR:
                    text = BstrText(result.Anonymous.Anonymous.Anonymous.bstrVal);
                    break;
                default:
                    hr = hr == SOk ? SFalse : hr;
                    break;
            }
        }

        PInvoke.VariantClear(&result);
        return hr;
    }

    public static int GetState(IAccessible* acc, int childId, out int state)
    {
        state = 0;
        VARIANT result = default;
        var hr = (int)Vtbl(acc)->get_accState_15(acc, ChildVariant(childId), &result);
        if (hr >= 0 && result.Anonymous.Anonymous.vt == VARENUM.VT_I4)
        {
            state = result.Anonymous.Anonymous.Anonymous.lVal;
        }

        PInvoke.VariantClear(&result);
        return hr;
    }

    public static int GetLocation(IAccessible* acc, int childId, out int left, out int top, out int width, out int height)
    {
        int l = 0, t = 0, w = 0, h = 0;
        var hr = (int)Vtbl(acc)->accLocation_23(acc, &l, &t, &w, &h, ChildVariant(childId));
        (left, top, width, height) = (l, t, w, h);
        return hr;
    }

    public static int GetChildCount(IAccessible* acc, out int count)
    {
        int c = 0;
        var hr = (int)Vtbl(acc)->get_accChildCount_9(acc, &c);
        count = c;
        return hr;
    }

    /// <summary><c>get_accChild</c>: the child object (owned) for a child id, or <c>null</c> if it is a simple element.</summary>
    public static int GetChild(IAccessible* acc, int childId, out IAccessible* child)
    {
        child = null;
        IDispatch* dispatch = null;
        var hr = (int)Vtbl(acc)->get_accChild_10(acc, ChildVariant(childId), &dispatch);
        if (hr == SOk && dispatch is not null)
        {
            child = QueryAccessible((IUnknown*)dispatch);
            ((IUnknown*)dispatch)->Release();
        }

        return hr;
    }

    /// <summary>
    /// <c>accHitTest</c> at a point in the server's coordinates: <paramref name="child"/> (owned) for a child object,
    /// <paramref name="childId"/> for itself (0) or a simple element; <c>S_FALSE</c> = outside.
    /// </summary>
    public static int HitTest(IAccessible* acc, int x, int y, out IAccessible* child, out int childId)
    {
        child = null;
        childId = 0;
        VARIANT result = default;
        var hr = (int)Vtbl(acc)->accHitTest_25(acc, x, y, &result);
        if (hr == SOk)
        {
            switch (result.Anonymous.Anonymous.vt)
            {
                case VARENUM.VT_I4:
                    childId = result.Anonymous.Anonymous.Anonymous.lVal;
                    break;
                case VARENUM.VT_DISPATCH when result.Anonymous.Anonymous.Anonymous.pdispVal is not null:
                    child = QueryAccessible((IUnknown*)result.Anonymous.Anonymous.Anonymous.pdispVal);
                    break;
                default:
                    hr = SFalse;
                    break;
            }
        }

        PInvoke.VariantClear(&result);
        return hr;
    }

    /// <summary>
    /// The children via <c>AccessibleChildren</c>; child ids that turn out to be full objects (<c>get_accChild</c>) are returned as
    /// objects. The caller owns every returned object reference.
    /// </summary>
    public static int GetChildren(IAccessible* acc, int max, out List<AccessibleChild> children)
    {
        children = [];
        var hr = GetChildCount(acc, out var count);
        if (hr < 0)
        {
            return hr;
        }

        count = Math.Min(count, max);
        if (count <= 0)
        {
            return SOk;
        }

        var buffer = new VARIANT[count];
        int obtained;
        fixed (VARIANT* p = buffer)
        {
            hr = (int)PInvoke.AccessibleChildren(acc, 0, count, p, &obtained);
            if (hr < 0)
            {
                return hr;
            }

            for (var i = 0; i < obtained; i++)
            {
                var v = &p[i];
                switch (v->Anonymous.Anonymous.vt)
                {
                    case VARENUM.VT_DISPATCH when v->Anonymous.Anonymous.Anonymous.pdispVal is not null:
                        var obj = QueryAccessible((IUnknown*)v->Anonymous.Anonymous.Anonymous.pdispVal);
                        if (obj is not null)
                        {
                            children.Add(new AccessibleChild(obj, 0));
                        }

                        break;
                    case VARENUM.VT_I4:
                        var id = v->Anonymous.Anonymous.Anonymous.lVal;
                        if (id == 0)
                        {
                            break;
                        }

                        children.Add(GetChild(acc, id, out var full) == SOk && full is not null ? new AccessibleChild(full, 0) : new AccessibleChild(null, id));
                        break;
                }

                PInvoke.VariantClear(v);
            }
        }

        return SOk;
    }

    /// <summary>The window of an accessible object (<c>WindowFromAccessibleObject</c>), 0 if it has none.</summary>
    public static long WindowOf(IAccessible* acc)
    {
        HWND hwnd = default;
        return PInvoke.WindowFromAccessibleObject(acc, &hwnd).Succeeded ? (long)(nint)hwnd.Value : 0;
    }

    /// <summary>COM identity (<c>IUnknown</c>) of an object, for comparing two references; the pointer is not kept.</summary>
    public static nint Identity(IAccessible* acc)
    {
        var iid = MsaaIds.IUnknown;
        void* unknown;
        if (((IUnknown*)acc)->QueryInterface(&iid, &unknown).Failed || unknown is null)
        {
            return 0;
        }

        ((IUnknown*)unknown)->Release();
        return (nint)unknown;
    }

    /// <summary><c>AccessibleObjectFromWindow</c> (owned), or the failing HRESULT.</summary>
    public static int FromWindow(long window, int objectId, out IAccessible* acc)
    {
        var iid = MsaaIds.IAccessible;
        void* result = null;
        var hr = (int)PInvoke.AccessibleObjectFromWindow(new HWND((nint)window), unchecked((uint)objectId), &iid, &result);
        acc = hr >= 0 ? (IAccessible*)result : null;
        return acc is null && hr >= 0 ? unchecked((int)0x80004005) : hr;
    }

    /// <summary>
    /// IA2 of an object via <c>IServiceProvider::QueryService(IID_IAccessible, IID_IAccessible2)</c> (falls back to a plain
    /// <c>QueryInterface</c>). <c>null</c> without IA2 (also when the IA2 proxy is not registered: <c>REGDB_E_IIDNOTREG</c>).
    /// The wrappers are unique instances, released before returning (never by a finalizer on another thread).
    /// </summary>
    public static Ia2Info? ReadIa2(IAccessible* acc)
    {
        var ia2 = QueryIa2(acc);
        if (ia2 == 0)
        {
            return null;
        }

        var wrapper = s_wrappers.GetOrCreateObjectForComInstance(ia2, CreateObjectFlags.UniqueInstance);
        Marshal.Release(ia2);
        try
        {
            if (wrapper is not IAccessible2Com accessible2)
            {
                return null;
            }

            int? role = accessible2.role(out var r) == SOk ? r : null;
            int? unique = accessible2.get_uniqueID(out var u) == SOk ? u : null;
            var window = accessible2.get_windowHandle(out var w) == SOk ? (long)w : 0;
            var attributes = accessible2.get_attributes(out var a) == SOk ? a : null;
            var states = accessible2.get_states(out var s) == SOk ? s : 0;
            return new Ia2Info(role, unique, window, attributes, states);
        }
        catch (Exception ex) when (ex is InvalidCastException or COMException)
        {
            return null;
        }
        finally
        {
            ((ComObject)wrapper).FinalRelease();
        }
    }

    private static nint QueryIa2(IAccessible* acc)
    {
        var wrapper = s_wrappers.GetOrCreateObjectForComInstance((nint)acc, CreateObjectFlags.UniqueInstance);
        try
        {
            if (wrapper is IServiceProviderCom provider && provider.QueryService(MsaaIds.IAccessible, MsaaIds.IAccessible2, out var viaService) >= 0 && viaService != 0)
            {
                return viaService;
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or COMException)
        {
            // no service provider: try the interface itself
        }
        finally
        {
            ((ComObject)wrapper).FinalRelease();
        }

        var iid = MsaaIds.IAccessible2;
        void* direct;
        return ((IUnknown*)acc)->QueryInterface(&iid, &direct).Succeeded ? (nint)direct : 0;
    }

    private static IAccessible* QueryAccessible(IUnknown* unknown)
    {
        var iid = MsaaIds.IAccessible;
        void* acc;
        return unknown->QueryInterface(&iid, &acc).Succeeded ? (IAccessible*)acc : null;
    }

    private static int GetString(
        IAccessible* acc, int childId, delegate* unmanaged[Stdcall]<IAccessible*, VARIANT, BSTR*, HRESULT> getter, out string? value)
    {
        BSTR result = default;
        var hr = (int)getter(acc, ChildVariant(childId), &result);
        value = hr == SOk ? BstrText(result) : null;
        if (result.Value is not null)
        {
            PInvoke.SysFreeString(result);
        }

        return hr;
    }

    private static string? BstrText(BSTR bstr) => bstr.Value is null ? null : Marshal.PtrToStringBSTR((nint)bstr.Value);
}
