using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.Win32;
using Windows.Win32.System.WinRT;

namespace Uix.Driver.Ocr.Interop;

/// <summary>A WinRT call failed with an HRESULT.</summary>
internal sealed class WinRtException(string message, int hresult) : Exception($"{message} (HRESULT 0x{hresult:X8})")
{
    public int HResult2 { get; } = hresult;
}

/// <summary>
/// One owned reference to a WinRT object as <typeparamref name="T"/> (a unique RCW, P-O1): <see cref="Dispose"/> releases it right
/// away (<c>ComObject.FinalRelease</c>), never the finalizer. Only used on the thread that created it (the OCR worker).
/// </summary>
internal sealed class WinRtRef<T> : IDisposable
    where T : class
{
    private object? _wrapper;

    internal WinRtRef(object wrapper, T value)
    {
        _wrapper = wrapper;
        Value = value;
        Interlocked.Increment(ref WinRtDiagnostics.s_live);
    }

    public T Value { get; }

    /// <summary>Another interface of the same object (queried on the cast; shares this reference's lifetime).</summary>
    public TOther As<TOther>(string what)
        where TOther : class =>
        (_wrapper ?? throw new ObjectDisposedException(typeof(T).Name)) as TOther
        ?? throw new WinRtException($"{what}: interface {typeof(TOther).Name} not supported", unchecked((int)0x80004002)); // E_NOINTERFACE

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _wrapper, null) is ComObject wrapper)
        {
            wrapper.FinalRelease();
            Interlocked.Decrement(ref WinRtDiagnostics.s_live);
        }
    }
}

/// <summary>Counters for leak tests (SPEC-PHASE5 §4.1).</summary>
public static class WinRtDiagnostics
{
    internal static long s_live;
    internal static long s_strings;

    /// <summary>WinRT references currently held by Uix (0 when no recognition runs).</summary>
    public static long LiveReferences => Interlocked.Read(ref s_live);

    /// <summary>HSTRINGs created by Uix and not yet deleted.</summary>
    public static long LiveStrings => Interlocked.Read(ref s_strings);
}

/// <summary>Activation, wrapping and HSTRINGs (the narrow ABI layer of D1).</summary>
internal static unsafe class WinRt
{
    private static readonly StrategyBasedComWrappers s_wrappers = new();

    /// <summary>Joins the multithreaded apartment as a WinRT thread (the OCR worker, once).</summary>
    public static void InitializeThread()
    {
        var hr = PInvoke.RoInitialize(RO_INIT_TYPE.RO_INIT_MULTITHREADED);
        // S_FALSE: already initialised; RPC_E_CHANGED_MODE cannot happen on our own thread.
        if (hr.Failed)
        {
            throw new WinRtException("RoInitialize failed", hr.Value);
        }
    }

    public static void UninitializeThread() => PInvoke.RoUninitialize();

    /// <summary>The activation factory (or statics) of a runtime class as <typeparamref name="T"/>.</summary>
    public static WinRtRef<T> GetActivationFactory<T>(string runtimeClass, Guid iid)
        where T : class
    {
        var name = CreateString(runtimeClass);
        try
        {
            void* factory;
            var hr = PInvoke.RoGetActivationFactory(new HSTRING(name), &iid, &factory);
            if (hr.Failed)
            {
                throw new WinRtException($"RoGetActivationFactory({runtimeClass}) failed", hr.Value);
            }

            return Wrap<T>((nint)factory, runtimeClass);
        }
        finally
        {
            DeleteString(name);
        }
    }

    /// <summary>
    /// Takes over the reference in <paramref name="pointer"/> (it is released here, the wrapper holds its own) and queries
    /// <typeparamref name="T"/>; <paramref name="pointer"/> 0 is an error.
    /// </summary>
    public static WinRtRef<T> Wrap<T>(nint pointer, string what)
        where T : class
    {
        if (pointer == 0)
        {
            throw new WinRtException($"{what}: null object", unchecked((int)0x80004003)); // E_POINTER
        }

        var wrapper = s_wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
        Marshal.Release(pointer);
        if (wrapper is not T value)
        {
            ((ComObject)wrapper).FinalRelease();
            throw new WinRtException($"{what}: interface {typeof(T).Name} not supported", unchecked((int)0x80004002)); // E_NOINTERFACE
        }

        return new WinRtRef<T>(wrapper, value);
    }

    /// <summary>
    /// A wrapped object as an argument of type <paramref name="iid"/>: <see cref="ComWrappers.TryGetComInstance"/> gives the object's
    /// identity (<c>IUnknown</c>), which only works where WinRT expects another interface if that interface happens to come first in the
    /// implementation – so the interface is queried. Dispose after the call (releases the queried pointer).
    /// </summary>
    public static WinRtArgument Argument<T>(WinRtRef<T> reference, string iid)
        where T : class
    {
        if (!ComWrappers.TryGetComInstance(reference.Value, out var identity))
        {
            throw new InvalidOperationException($"{typeof(T).Name} is not a COM object.");
        }

        try
        {
            var interfaceId = new Guid(iid);
            Check(Marshal.QueryInterface(identity, in interfaceId, out var pointer), $"QueryInterface({iid})");
            return new WinRtArgument(pointer);
        }
        finally
        {
            Marshal.Release(identity);
        }
    }

    /// <summary>Checks an HRESULT.</summary>
    public static void Check(int hresult, string what)
    {
        if (hresult < 0)
        {
            throw new WinRtException(what, hresult);
        }
    }

    public static nint CreateString(string value)
    {
        HSTRING result;
        fixed (char* chars = value)
        {
            var hr = PInvoke.WindowsCreateString(chars, (uint)value.Length, &result);
            if (hr.Failed)
            {
                throw new WinRtException("WindowsCreateString failed", hr.Value);
            }
        }

        if ((nint)result.Value != 0)
        {
            Interlocked.Increment(ref WinRtDiagnostics.s_strings);
        }

        return (nint)result.Value;
    }

    public static void DeleteString(nint value)
    {
        if (value != 0)
        {
            PInvoke.WindowsDeleteString(new HSTRING(value));
            Interlocked.Decrement(ref WinRtDiagnostics.s_strings);
        }
    }

    /// <summary>Reads and deletes an HSTRING returned by WinRT (0 = empty string).</summary>
    public static string TakeString(nint value)
    {
        if (value == 0)
        {
            return "";
        }

        try
        {
            uint length;
            var chars = PInvoke.WindowsGetStringRawBuffer(new HSTRING(value), &length);
            return new string(chars.Value, 0, (int)length);
        }
        finally
        {
            PInvoke.WindowsDeleteString(new HSTRING(value)); // returned by WinRT: not counted in LiveStrings
        }
    }
}

/// <summary>An interface pointer passed as an argument (<see cref="WinRt.Argument"/>); released on dispose.</summary>
internal readonly struct WinRtArgument(nint pointer) : IDisposable
{
    public nint Pointer { get; } = pointer;

    public void Dispose()
    {
        if (Pointer != 0)
        {
            Marshal.Release(Pointer);
        }
    }
}
