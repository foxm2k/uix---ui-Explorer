using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Uix.Tests.Shared.Sap;

namespace Uix.TestApp.Sap;

/// <summary>IDispatch (oaidl.idl) as the server side declares it; no type information (<c>GetTypeInfoCount</c> = 0).</summary>
[GeneratedComInterface]
[Guid("00020400-0000-0000-C000-000000000046")]
internal partial interface IDispatchServer
{
    [PreserveSig] int GetTypeInfoCount(out uint count);

    [PreserveSig] int GetTypeInfo(uint index, uint lcid, out nint typeInfo);

    [PreserveSig] int GetIDsOfNames(in Guid riid, nint names, uint count, uint lcid, nint dispIds);

    [PreserveSig] int Invoke(int dispId, in Guid riid, uint lcid, ushort flags, nint dispParams, nint result, nint excepInfo, nint argErr);
}

/// <summary>
/// Serves the objects of a <see cref="SapFakeWorld"/> through a self-implemented late-bound <c>IDispatch</c> (S30): names get DISPIDs
/// on first use (one table for all objects, like a dual interface with fixed ids), every call goes to the world on the STA of the
/// TestApp. No type library, no registry.
/// </summary>
internal sealed class DispatchServer(SapFakeWorld world)
{
    public const int DispIdPropertyPut = -3;

    private const int SOk = 0;
    private const int ENotImpl = unchecked((int)0x80004001);
    private const int EInvalidArg = unchecked((int)0x80070057);
    private const int EFail = unchecked((int)0x80004005);
    private const int DispEUnknownName = unchecked((int)0x80020006);
    private const int DispEMemberNotFound = unchecked((int)0x80020003);
    private const int DispEException = unchecked((int)0x80020009);
    private const int DispEBadParamCount = unchecked((int)0x8002000E);

    private static readonly Guid s_iidDispatch = new("00020400-0000-0000-C000-000000000046");

    private readonly Dictionary<string, int> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _names = [""];
    private readonly ConditionalWeakTable<object, DispatchObject> _wrappers = new();

    public StrategyBasedComWrappers Wrappers { get; } = new();

    public SapFakeWorld World { get; } = world;

    /// <summary>An owned <c>IDispatch*</c> for a world object (the caller releases it).</summary>
    public nint DispatchFor(object target)
    {
        var wrapper = _wrappers.GetValue(target, t => new DispatchObject(t, this));
        var unknown = Wrappers.GetOrCreateComInterfaceForObject(wrapper, CreateComInterfaceFlags.None);
        try
        {
            var iid = s_iidDispatch;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out var dispatch));
            return dispatch;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public unsafe int GetIDsOfNames(nint names, uint count, nint dispIds)
    {
        if (names == 0 || dispIds == 0 || count == 0)
        {
            return EInvalidArg;
        }

        var nameArray = (char**)names;
        var ids = (int*)dispIds;
        var name = new string(nameArray[0]);
        if (name.Length == 0)
        {
            ids[0] = -1;
            return DispEUnknownName;
        }

        if (!_ids.TryGetValue(name, out var id))
        {
            id = _names.Count;
            _names.Add(name);
            _ids[name] = id;
        }

        ids[0] = id;
        for (var i = 1; i < count; i++)
        {
            ids[i] = -1; // no named arguments
        }

        return count > 1 ? DispEUnknownName : SOk;
    }

    public unsafe int Invoke(object target, int dispId, ushort flags, nint dispParams, nint result, nint excepInfo)
    {
        if (dispId <= 0 || dispId >= _names.Count)
        {
            return DispEMemberNotFound;
        }

        var member = _names[dispId];
        var parameters = (DispParams*)dispParams;
        var count = parameters is null ? 0 : (int)parameters->CArgs;
        var named = parameters is null ? 0 : (int)parameters->CNamedArgs;
        var variants = parameters is null ? null : (ComVariant*)parameters->RgVarg;
        try
        {
            const ushort propertyPut = 4;
            if ((flags & propertyPut) != 0)
            {
                if (count != 1 || named != 1 || ((int*)parameters->RgDispIdNamedArgs)[0] != DispIdPropertyPut)
                {
                    return DispEBadParamCount;
                }

                World.Put(target, member, FromVariant(variants[0]));
                return SOk;
            }

            var args = new object?[count - named];
            for (var i = 0; i < args.Length; i++)
            {
                args[i] = FromVariant(variants[count - 1 - i]); // arguments arrive in reverse order
            }

            var value = World.Call(target, member, args);
            if (result != 0)
            {
                *(ComVariant*)result = ToVariant(value);
            }

            return SOk;
        }
        catch (SapFakeException ex) when (ex.HResult32 == SapFakeException.DispException)
        {
            if (excepInfo != 0)
            {
                var info = (ExcepInfo*)excepInfo;
                *info = default;
                info->BstrSource = Marshal.StringToBSTR("Uix SAP TestApp");
                info->BstrDescription = Marshal.StringToBSTR(ex.Message);
                info->Scode = ex.HResult32;
            }

            return DispEException;
        }
        catch (SapFakeException ex)
        {
            return ex.HResult32;
        }
        catch (ArgumentException)
        {
            return EInvalidArg;
        }
        catch (Exception)
        {
            return EFail;
        }
    }

    private static object? FromVariant(ComVariant variant) => variant.VarType switch
    {
        VarEnum.VT_EMPTY or VarEnum.VT_NULL => null,
        VarEnum.VT_BSTR => variant.As<string>(),
        VarEnum.VT_I4 or VarEnum.VT_INT => variant.As<int>(),
        VarEnum.VT_I2 => (int)variant.As<short>(),
        VarEnum.VT_UI1 => (int)variant.As<byte>(),
        VarEnum.VT_BOOL => variant.As<bool>(),
        _ => throw new ArgumentException($"Unsupported argument type {variant.VarType}."),
    };

    private ComVariant ToVariant(object? value) => value switch
    {
        null => default,
        string s => ComVariant.Create(s),
        bool b => ComVariant.Create(b),
        int i => ComVariant.Create(i),
        long l => ComVariant.Create(checked((int)l)),
        _ => ComVariant.CreateRaw(VarEnum.VT_DISPATCH, DispatchFor(value)),
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct DispParams
    {
        public nint RgVarg;
        public nint RgDispIdNamedArgs;
        public uint CArgs;
        public uint CNamedArgs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExcepInfo
    {
        public ushort WCode;
        public ushort WReserved;
        public nint BstrSource;
        public nint BstrDescription;
        public nint BstrHelpFile;
        public uint DwHelpContext;
        public nint PvReserved;
        public nint PfnDeferredFillIn;
        public int Scode;
    }
}

/// <summary>One world object as a COM object (its identity stays the same for the object's lifetime).</summary>
[GeneratedComClass]
internal sealed partial class DispatchObject(object target, DispatchServer server) : IDispatchServer
{
    public int GetTypeInfoCount(out uint count)
    {
        count = 0;
        return 0;
    }

    public int GetTypeInfo(uint index, uint lcid, out nint typeInfo)
    {
        typeInfo = 0;
        return unchecked((int)0x80004001); // E_NOTIMPL: no type information (late-bound only)
    }

    public int GetIDsOfNames(in Guid riid, nint names, uint count, uint lcid, nint dispIds) => server.GetIDsOfNames(names, count, dispIds);

    public int Invoke(int dispId, in Guid riid, uint lcid, ushort flags, nint dispParams, nint result, nint excepInfo, nint argErr) =>
        server.Invoke(target, dispId, flags, dispParams, result, excepInfo);
}
