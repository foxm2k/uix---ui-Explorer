using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;

namespace Uix.Driver.Sap.Com;

/// <summary>
/// <see cref="ISapGuiApi"/> over the Running Object Table and late-bound <c>IDispatch</c> (SPEC-PHASE6 §11.1, P-S1 in ARCHITECTURE
/// §17.1): raw vtable calls (<c>GetIDsOfNames</c>/<c>Invoke</c>), a DISPID cache per <c>(Type, member)</c>, no type library and no SAP
/// binary. One instance per STA lane: it must be created, used and disposed on that thread; every <c>IDispatch</c> pointer it hands
/// out is released here, on that thread (invariant 15).
/// </summary>
internal sealed unsafe class NativeSapGuiApi : ISapGuiApi
{
    private const int DispIdPropertyPut = -3;
    private const uint LocaleInvariant = 0x0409;

    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly Dictionary<long, nint> _objects = [];
    private readonly Dictionary<long, string> _types = [];
    private readonly Dictionary<(string Type, string Member), int> _dispIds = [];
    private long _next;
    private bool _disposed;

    public static ISapGuiApiFactory Factory { get; } = new NativeFactory();

    public string Source => "ROT";

    public int LiveReferences => _objects.Count;

    public IReadOnlyList<SapRef> FindRotObjects(IReadOnlyCollection<string> names)
    {
        EnsureOwner();
        var result = new List<SapRef>();
        IRunningObjectTable* rot = null;
        IBindCtx* context = null;
        IEnumMoniker* monikers = null;
        try
        {
            Check(PInvoke.GetRunningObjectTable(0, &rot), "GetRunningObjectTable");
            Check(PInvoke.CreateBindCtx(0, &context), "CreateBindCtx");
            Check((*(IRunningObjectTable.Vtbl**)rot)->EnumRunning_10(rot, &monikers), "EnumRunning");
            while (true)
            {
                IMoniker* moniker = null;
                uint fetched = 0;
                if ((*(IEnumMoniker.Vtbl**)monikers)->Next_4(monikers, 1, &moniker, &fetched).Value != 0 || fetched != 1 || moniker is null)
                {
                    break;
                }

                try
                {
                    PWSTR display = default;
                    if ((*(IMoniker.Vtbl**)moniker)->GetDisplayName_21(moniker, context, null, &display).Failed)
                    {
                        continue;
                    }

                    var name = new string(display.Value).TrimStart('!');
                    PInvoke.CoTaskMemFree(display.Value);
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Unpacking the proxy calls into the server's apartment: it blocks while SAP GUI's thread is busy (P-S1); the lane's
                    // watchdog limits it.
                    IUnknown* unknown = null;
                    if ((*(IRunningObjectTable.Vtbl**)rot)->GetObject_7(rot, moniker, &unknown).Failed || unknown is null)
                    {
                        continue;
                    }

                    void* dispatch = null;
                    var iid = IDispatch.IID_Guid;
                    var hr = (*(IUnknown.Vtbl**)unknown)->QueryInterface_1(unknown, &iid, &dispatch);
                    (*(IUnknown.Vtbl**)unknown)->Release_3(unknown);
                    if (hr.Succeeded && dispatch is not null)
                    {
                        result.Add(Track((IDispatch*)dispatch));
                    }
                }
                finally
                {
                    (*(IMoniker.Vtbl**)moniker)->Release_3(moniker);
                }
            }
        }
        finally
        {
            if (monikers is not null)
            {
                (*(IEnumMoniker.Vtbl**)monikers)->Release_3(monikers);
            }

            if (context is not null)
            {
                (*(IBindCtx.Vtbl**)context)->Release_3(context);
            }

            if (rot is not null)
            {
                (*(IRunningObjectTable.Vtbl**)rot)->Release_3(rot);
            }
        }

        return result;
    }

    public SapValue Get(SapRef target, string member)
    {
        var value = Call(target, member, DISPATCH_FLAGS.DISPATCH_PROPERTYGET, [], put: false);
        if (member == SapMembers.Type && value.Kind == SapValueKind.String && value.String is { } type)
        {
            _types[target.Value] = type;
        }

        return value;
    }

    public SapValue Invoke(SapRef target, string member, IReadOnlyList<SapValue> arguments) =>
        Call(target, member, DISPATCH_FLAGS.DISPATCH_METHOD | DISPATCH_FLAGS.DISPATCH_PROPERTYGET, arguments, put: false);

    public void Put(SapRef target, string member, SapValue value) =>
        Call(target, member, DISPATCH_FLAGS.DISPATCH_PROPERTYPUT, [value], put: true);

    public void Release(SapRef target)
    {
        EnsureOwner();
        if (_objects.Remove(target.Value, out var pointer))
        {
            _types.Remove(target.Value);
            ReleasePointer((IDispatch*)pointer);
        }
    }

    public void Dispose()
    {
        if (_disposed || Environment.CurrentManagedThreadId != _ownerThread)
        {
            return; // never release an STA's proxies from another thread; the lane's worker disposes on its own thread
        }

        _disposed = true;
        foreach (var pointer in _objects.Values)
        {
            ReleasePointer((IDispatch*)pointer);
        }

        _objects.Clear();
        _types.Clear();
    }

    private SapValue Call(SapRef target, string member, DISPATCH_FLAGS flags, IReadOnlyList<SapValue> arguments, bool put)
    {
        EnsureOwner();
        if (SapMembers.IsForbidden(member))
        {
            throw new InvalidOperationException($"The SAP GUI Scripting member '{member}' is never called (invariant 26).");
        }

        if (!_objects.TryGetValue(target.Value, out var pointer))
        {
            throw new SapComException(member, unchecked((int)0x800401FD)); // CO_E_OBJNOTCONNECTED: released or never ours
        }

        var dispatch = (IDispatch*)pointer;
        var dispId = DispId(target, dispatch, member);
        var count = arguments.Count;
        var args = stackalloc VARIANT[Math.Max(1, count)];
        for (var i = 0; i < count; i++)
        {
            args[count - 1 - i] = ToVariant(arguments[i]); // IDispatch takes the arguments in reverse order
        }

        var named = DispIdPropertyPut;
        var parameters = new DISPPARAMS
        {
            rgvarg = args,
            cArgs = (uint)count,
            rgdispidNamedArgs = put ? &named : null,
            cNamedArgs = put ? 1u : 0u,
        };
        VARIANT result = default;
        EXCEPINFO exception = default;
        uint argError = 0;
        var empty = Guid.Empty;
        HRESULT hr;
        try
        {
            hr = (*(IDispatch.Vtbl**)dispatch)->Invoke_7(dispatch, dispId, &empty, LocaleInvariant, flags, &parameters, put ? null : &result, &exception, &argError);
        }
        finally
        {
            for (var i = 0; i < count; i++)
            {
                PInvoke.VariantClear(&args[i]);
            }

            FreeException(ref exception);
        }

        if (hr.Failed)
        {
            PInvoke.VariantClear(&result);
            throw new SapComException(member, hr.Value);
        }

        return put ? SapValue.Empty : FromVariant(ref result);
    }

    private int DispId(SapRef target, IDispatch* dispatch, string member)
    {
        var type = _types.GetValueOrDefault(target.Value);
        if (type is not null && _dispIds.TryGetValue((type, member), out var cached))
        {
            return cached;
        }

        int id = 0;
        var empty = Guid.Empty;
        fixed (char* name = member)
        {
            var names = new PWSTR(name);
            var hr = (*(IDispatch.Vtbl**)dispatch)->GetIDsOfNames_6(dispatch, &empty, &names, 1, LocaleInvariant, &id);
            if (hr.Failed)
            {
                throw new SapComException(member, hr.Value);
            }
        }

        if (type is not null)
        {
            _dispIds[(type, member)] = id;
        }

        return id;
    }

    private SapRef Track(IDispatch* dispatch)
    {
        var id = ++_next;
        _objects[id] = (nint)dispatch;
        return new SapRef(id);
    }

    private SapValue FromVariant(ref VARIANT variant)
    {
        var vt = variant.Anonymous.Anonymous.vt;
        ref var data = ref variant.Anonymous.Anonymous.Anonymous;
        try
        {
            switch (vt)
            {
                case VARENUM.VT_EMPTY:
                case VARENUM.VT_NULL:
                    return SapValue.Empty;
                case VARENUM.VT_BSTR:
                    return SapValue.Of(data.bstrVal.Value is null ? "" : data.bstrVal.ToString());
                case VARENUM.VT_BOOL:
                    return SapValue.Of(data.boolVal.Value != 0);
                case VARENUM.VT_I1:
                    return SapValue.Of((long)data.cVal.Value);
                case VARENUM.VT_UI1:
                    return SapValue.Of((long)data.bVal);
                case VARENUM.VT_I2:
                    return SapValue.Of((long)data.iVal);
                case VARENUM.VT_UI2:
                    return SapValue.Of((long)data.uiVal);
                case VARENUM.VT_I4:
                case VARENUM.VT_INT:
                    return SapValue.Of((long)data.lVal);
                case VARENUM.VT_UI4:
                case VARENUM.VT_UINT:
                    return SapValue.Of((long)data.ulVal);
                case VARENUM.VT_I8:
                    return SapValue.Of(data.llVal);
                case VARENUM.VT_R8 when data.dblVal == Math.Floor(data.dblVal):
                    return SapValue.Of((long)data.dblVal);
                case VARENUM.VT_DISPATCH:
                    {
                        var dispatch = data.pdispVal;
                        if (dispatch is null)
                        {
                            return SapValue.Empty;
                        }

                        data.pdispVal = null; // ownership moves to the table; VariantClear must not release it
                        variant.Anonymous.Anonymous.vt = VARENUM.VT_EMPTY;
                        return SapValue.Of(Track(dispatch));
                    }

                case VARENUM.VT_UNKNOWN:
                    {
                        var unknown = data.punkVal;
                        if (unknown is null)
                        {
                            return SapValue.Empty;
                        }

                        void* dispatch = null;
                        var iid = IDispatch.IID_Guid;
                        return (*(IUnknown.Vtbl**)unknown)->QueryInterface_1(unknown, &iid, &dispatch).Succeeded && dispatch is not null
                            ? SapValue.Of(Track((IDispatch*)dispatch))
                            : SapValue.Empty;
                    }

                default:
                    return SapValue.Empty;
            }
        }
        finally
        {
            fixed (VARIANT* pointer = &variant)
            {
                PInvoke.VariantClear(pointer);
            }
        }
    }

    private VARIANT ToVariant(SapValue value)
    {
        VARIANT variant = default;
        ref var inner = ref variant.Anonymous.Anonymous;
        switch (value.Kind)
        {
            case SapValueKind.String:
                inner.vt = VARENUM.VT_BSTR;
                fixed (char* text = value.String ?? "")
                {
                    inner.Anonymous.bstrVal = PInvoke.SysAllocString(text);
                }

                break;
            case SapValueKind.Int:
                inner.vt = VARENUM.VT_I4;
                inner.Anonymous.lVal = checked((int)value.Int);
                break;
            case SapValueKind.Bool:
                inner.vt = VARENUM.VT_BOOL;
                inner.Anonymous.boolVal = new VARIANT_BOOL((short)(value.Bool ? -1 : 0));
                break;
            case SapValueKind.Object when _objects.TryGetValue(value.Object.Value, out var pointer):
                inner.vt = VARENUM.VT_DISPATCH;
                inner.Anonymous.pdispVal = (IDispatch*)pointer;
                (*(IDispatch.Vtbl**)pointer)->AddRef_2((IDispatch*)pointer); // VariantClear releases the argument's reference
                break;
            default:
                inner.vt = VARENUM.VT_EMPTY;
                break;
        }

        return variant;
    }

    private static void FreeException(ref EXCEPINFO exception)
    {
        if (exception.bstrSource.Value is not null)
        {
            PInvoke.SysFreeString(exception.bstrSource);
        }

        if (exception.bstrDescription.Value is not null)
        {
            PInvoke.SysFreeString(exception.bstrDescription);
        }

        if (exception.bstrHelpFile.Value is not null)
        {
            PInvoke.SysFreeString(exception.bstrHelpFile);
        }

        exception = default;
    }

    private static void ReleasePointer(IDispatch* dispatch)
    {
        try
        {
            (*(IDispatch.Vtbl**)dispatch)->Release_3(dispatch); // returns at once, also for a dead server's proxy (P-S1)
        }
        catch (Exception)
        {
            // best effort: the server is gone
        }
    }

    private static void Check(HRESULT hr, string call)
    {
        if (hr.Failed)
        {
            throw new SapComException(call, hr.Value);
        }
    }

    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _ownerThread)
        {
            throw new InvalidOperationException("SAP GUI Scripting objects may only be used on the STA lane that owns them.");
        }
    }

    private sealed class NativeFactory : ISapGuiApiFactory
    {
        public ISapGuiApi Create() => new NativeSapGuiApi();
    }
}
