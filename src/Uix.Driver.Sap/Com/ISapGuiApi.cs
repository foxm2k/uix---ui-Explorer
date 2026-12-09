using System.Globalization;

namespace Uix.Driver.Sap.Com;

/// <summary>
/// An object of the SAP GUI Scripting model as the API instance of one STA lane holds it (opaque; 0 = none). The caller owns every
/// reference it gets back and gives it back with <see cref="ISapGuiApi.Release"/> exactly once, on the same lane (invariant 15).
/// </summary>
public readonly record struct SapRef(long Value)
{
    public bool IsNull => Value == 0;

    public override string ToString() => IsNull ? "null" : "#" + Value.ToString(CultureInfo.InvariantCulture);
}

public enum SapValueKind
{
    Empty,
    String,
    Int,
    Bool,
    Object,
}

/// <summary>A late-bound value: what <c>IDispatch::Invoke</c> returned (or gets as argument), reduced to the kinds the driver needs.</summary>
public readonly record struct SapValue(SapValueKind Kind, string? String = null, long Int = 0, bool Bool = false, SapRef Object = default)
{
    public static SapValue Empty { get; } = new(SapValueKind.Empty);

    public static SapValue Of(string value) => new(SapValueKind.String, String: value);

    public static SapValue Of(long value) => new(SapValueKind.Int, Int: value);

    public static SapValue Of(bool value) => new(SapValueKind.Bool, Bool: value);

    public static SapValue Of(SapRef value) => value.IsNull ? Empty : new(SapValueKind.Object, Object: value);

    /// <summary>The value as text (numbers and booleans formatted invariantly), <c>null</c> for empty values and objects.</summary>
    public string? AsString() => Kind switch
    {
        SapValueKind.String => String,
        SapValueKind.Int => Int.ToString(CultureInfo.InvariantCulture),
        SapValueKind.Bool => Bool ? "true" : "false",
        _ => null,
    };

    public long AsInt(long fallback = 0) => Kind switch
    {
        SapValueKind.Int => Int,
        SapValueKind.Bool => Bool ? 1 : 0,
        SapValueKind.String when long.TryParse(String, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
        _ => fallback,
    };

    public bool AsBool() => Kind switch
    {
        SapValueKind.Bool => Bool,
        SapValueKind.Int => Int != 0,
        SapValueKind.String => string.Equals(String, "true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Never prints a string value (it may be a field's text, invariant 19).</summary>
    public override string ToString() => Kind switch
    {
        SapValueKind.String => $"string({String?.Length ?? 0})",
        SapValueKind.Object => "object " + Object,
        _ => Kind.ToString(),
    };
}

/// <summary>A failed late-bound call with its HRESULT (the driver maps it to ElementStale, AccessDenied or Timeout).</summary>
public sealed class SapComException(string member, int hresult)
    : Exception($"SAP GUI Scripting call {member} failed with 0x{hresult:X8}.")
{
    public string Member { get; } = member;

    public int HResult32 { get; } = hresult;
}

/// <summary>
/// The SAP GUI Scripting API as plain late-bound calls (SPEC-PHASE6 §11.1, E9). The real implementation
/// (<see cref="NativeSapGuiApi"/>) calls <c>IDispatch</c> through raw vtables – no SAP type library, no SAP binary; tests use a fake.
/// <list type="bullet">
/// <item>One instance per STA lane, created on that lane's thread by <see cref="ISapGuiApiFactory"/>; every call comes from that thread.</item>
/// <item>Member names are checked against <see cref="SapMembers"/> before they reach this interface (invariant 26); implementations
/// refuse forbidden members again.</item>
/// <item>Returned objects belong to the caller (<see cref="Release"/> exactly once). Calls can block as long as SAP GUI's thread is busy:
/// the lane's watchdog limits them.</item>
/// </list>
/// </summary>
public interface ISapGuiApi : IDisposable
{
    /// <summary>Where the objects come from (<c>ROT</c>, or a test name).</summary>
    string Source { get; }

    /// <summary>
    /// The objects registered in the Running Object Table whose display name (without a leading <c>!</c>, case-insensitive) is one of
    /// <paramref name="names"/> (SAP GUI: <c>SAPGUI</c>), as new references in ROT order.
    /// </summary>
    IReadOnlyList<SapRef> FindRotObjects(IReadOnlyCollection<string> names);

    /// <summary>A property read (<c>DISPATCH_PROPERTYGET</c>).</summary>
    SapValue Get(SapRef target, string member);

    /// <summary>A method call (<c>DISPATCH_METHOD | DISPATCH_PROPERTYGET</c>) with arguments in order.</summary>
    SapValue Invoke(SapRef target, string member, IReadOnlyList<SapValue> arguments);

    /// <summary>A property write (<c>DISPATCH_PROPERTYPUT</c>; actions only).</summary>
    void Put(SapRef target, string member, SapValue value);

    void Release(SapRef target);

    /// <summary>References handed out and not yet released (leak checks).</summary>
    int LiveReferences { get; }
}

/// <summary>Creates the API instance of one STA lane (called on that lane's thread).</summary>
public interface ISapGuiApiFactory
{
    ISapGuiApi Create();
}
