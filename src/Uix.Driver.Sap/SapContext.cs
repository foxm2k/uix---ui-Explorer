using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Driver.Sap.Com;
using Uix.Platform.Windows.Threading;
using Windows.Win32;
using Windows.Win32.System.Com;

namespace Uix.Driver.Sap;

/// <summary>Counters for the explicit-only guarantee and leak checks (tests, diagnostics).</summary>
public sealed class SapDiagnostics
{
    private long _calls;
    private long _contexts;
    private long _contextsCreated;
    private long _wrongThread;

    /// <summary>Late-bound calls made so far (ROT lookups included). Without explicit use this stays 0 (SPEC-PHASE6 §11.2).</summary>
    public long Calls => Interlocked.Read(ref _calls);

    /// <summary>STA contexts (lane apartments with an API instance) alive right now.</summary>
    public long Contexts => Interlocked.Read(ref _contexts);

    /// <summary>STA contexts created so far.</summary>
    public long ContextsCreated => Interlocked.Read(ref _contextsCreated);

    /// <summary>Calls or releases attempted on a thread that does not own the objects; must stay 0 (invariant 15).</summary>
    public long WrongThread => Interlocked.Read(ref _wrongThread);

    internal void Called() => Interlocked.Increment(ref _calls);

    internal void ContextCreated()
    {
        Interlocked.Increment(ref _contexts);
        Interlocked.Increment(ref _contextsCreated);
    }

    internal void ContextDisposed() => Interlocked.Decrement(ref _contexts);

    internal void OnWrongThread() => Interlocked.Increment(ref _wrongThread);
}

/// <summary>
/// The COM apartment of one STA worker of the SAP driver (ARCHITECTURE §6.4): it enters the STA, owns the lane's
/// <see cref="ISapGuiApi"/> and caches the scripting engine of the lane's SAP process. Everything is released on this thread when the
/// worker ends (idle lane closed, abandoned worker returned, shutdown) – invariant 15.
/// </summary>
internal sealed class SapContext : IDisposable
{
    private readonly SapDiagnostics _diagnostics;
    private readonly bool _uninitialize;
    private bool _disposed;

    public unsafe SapContext(ISapGuiApiFactory factory, SapDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
        OwnerThreadId = Environment.CurrentManagedThreadId;
        var hr = PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED);
        if (hr.Failed)
        {
            throw new InvalidOperationException($"SAP worker could not enter an STA (0x{(int)hr:X8}).");
        }

        _uninitialize = true;
        Api = factory.Create();
        diagnostics.ContextCreated();
    }

    public int OwnerThreadId { get; }

    public ISapGuiApi Api { get; }

    /// <summary>The lane this apartment serves (set on its first call).</summary>
    public WorkerLane? Lane { get; set; }

    /// <summary>The scripting engine (<c>GuiApplication</c>) of the lane's process, once found (kept until the worker ends).</summary>
    public SapRef Application { get; set; }

    public bool IsDisposed => _disposed;

    /// <summary>Forgets the cached engine (SAP GUI restarted, proxy dead) and releases it here.</summary>
    public void ForgetApplication()
    {
        if (!Application.IsNull)
        {
            Release(Application);
            Application = default;
        }
    }

    public void Release(SapRef reference)
    {
        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            _diagnostics.OnWrongThread();
            return;
        }

        try
        {
            Api.Release(reference);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"sap: release failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            _diagnostics.OnWrongThread(); // never from another thread; the worker disposes on its own thread
            return;
        }

        _disposed = true;
        ForgetApplication();
        Api.Dispose();
        if (_uninitialize)
        {
            PInvoke.CoUninitialize();
        }

        _diagnostics.ContextDisposed();
    }
}

/// <summary>
/// One call on an STA lane: every late-bound access goes through here and is checked against <see cref="SapMembers"/> (invariant 26);
/// objects it returns are released (on this thread) when the call ends, unless <see cref="Keep"/> moves them to the context.
/// </summary>
internal sealed class SapCall : IDisposable
{
    private readonly SapDiagnostics _diagnostics;
    private readonly List<SapRef> _owned = [];
    private readonly SapActionGrant? _grant;

    public SapCall(SapContext context, SapDiagnostics diagnostics, CancellationToken cancellationToken, SapActionGrant? grant = null)
    {
        Context = context;
        _diagnostics = diagnostics;
        CancellationToken = cancellationToken;
        _grant = grant;
    }

    public SapContext Context { get; }

    public CancellationToken CancellationToken { get; }

    private ISapGuiApi Api => Context.Api;

    /// <summary>ROT objects with one of the names (owned by this call).</summary>
    public IReadOnlyList<SapRef> FindRotObjects(IReadOnlyCollection<string> names)
    {
        Before();
        var found = Api.FindRotObjects(names);
        _owned.AddRange(found);
        return found;
    }

    /// <summary>A read (property): only members of <see cref="SapMembers.Read"/>.</summary>
    public SapValue Get(SapRef target, string member)
    {
        Require(member, SapMemberUse.Read);
        Before();
        return Own(Api.Get(target, member));
    }

    /// <summary>A side-effect-free method (search, collection access).</summary>
    public SapValue Invoke(SapRef target, string member, params SapValue[] arguments)
    {
        Require(member, SapMemberUse.Read);
        Before();
        return Own(Api.Invoke(target, member, arguments));
    }

    /// <summary>Right before a dispatch: not cancelled and the grant is still valid (nothing is sent otherwise).</summary>
    public void EnsureCanAct()
    {
        CancellationToken.ThrowIfCancellationRequested();
        RequireGrant(SapMembers.SetFocus);
    }

    /// <summary>A method of the action catalogue (S30b): only with a grant.</summary>
    public SapValue Act(SapRef target, string member, params SapValue[] arguments)
    {
        RequireGrant(member);
        Before();
        return Own(Api.Invoke(target, member, arguments));
    }

    /// <summary>A property write of the action catalogue (S30b): only with a grant.</summary>
    public void Put(SapRef target, string member, SapValue value)
    {
        RequireGrant(member);
        Before();
        Api.Put(target, member, value);
    }

    /// <summary>A read that may not exist on this object (<c>DISP_E_MEMBERNOTFOUND</c>/<c>DISP_E_UNKNOWNNAME</c> → empty).</summary>
    public SapValue TryGet(SapRef target, string member)
    {
        try
        {
            return Get(target, member);
        }
        catch (SapComException ex) when (SapErrors.IsMissingMember(ex.HResult32))
        {
            return SapValue.Empty;
        }
    }

    public string? GetString(SapRef target, string member) => TryGet(target, member).AsString();

    public long GetInt(SapRef target, string member, long fallback = 0) => TryGet(target, member).AsInt(fallback);

    public bool GetBool(SapRef target, string member) => TryGet(target, member).AsBool();

    /// <summary>An object property (owned by this call), empty if there is none.</summary>
    public SapRef GetObject(SapRef target, string member) => Get(target, member) is { Kind: SapValueKind.Object } value ? value.Object : default;

    /// <summary>Elements of a collection (<c>Count</c>, <c>ElementAt(i)</c>), at most <paramref name="max"/>.</summary>
    public IReadOnlyList<SapValue> Items(SapRef collection, int max)
    {
        var count = (int)Math.Min(GetInt(collection, SapMembers.Count), max);
        var items = new List<SapValue>(Math.Max(0, count));
        for (var i = 0; i < count; i++)
        {
            items.Add(Invoke(collection, SapMembers.ElementAt, SapValue.Of(i)));
        }

        return items;
    }

    /// <summary>Moves a reference from this call to the context (the caller stores it there; released when the worker ends).</summary>
    public SapRef Keep(SapRef reference)
    {
        _owned.Remove(reference);
        return reference;
    }

    public void Release(SapRef reference)
    {
        if (_owned.Remove(reference))
        {
            Context.Release(reference);
        }
    }

    public void Dispose()
    {
        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            Context.Release(_owned[i]);
        }

        _owned.Clear();
    }

    private SapValue Own(SapValue value)
    {
        if (value.Kind == SapValueKind.Object)
        {
            _owned.Add(value.Object);
        }

        return value;
    }

    private void Before()
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (Environment.CurrentManagedThreadId != Context.OwnerThreadId)
        {
            _diagnostics.OnWrongThread();
            throw new InvalidOperationException("SAP GUI Scripting calls may only run on the STA lane that owns the objects.");
        }

        _diagnostics.Called();
    }

    private static void Require(string member, SapMemberUse use)
    {
        if (!SapMembers.IsAllowed(member, use))
        {
            throw new InvalidOperationException($"The SAP GUI Scripting member '{member}' is not on the {use.ToString().ToLowerInvariant()} allowlist (invariant 26).");
        }
    }

    private void RequireGrant(string member)
    {
        if (_grant is null || !_grant.IsValid)
        {
            throw new InvalidOperationException($"'{member}' changes SAP GUI and needs an action grant of the ActionGuard (invariant 8).");
        }

        Require(member, SapMemberUse.Action);
    }
}

/// <summary>
/// Permission for one action to call members of the action catalogue (S30b, like <c>CdpActionGrant</c>): created only by the SAP action
/// executor, which exists only on a daemon with <c>--allow-actions</c> after the <c>ActionGuard</c> allowed the action.
/// </summary>
public sealed class SapActionGrant
{
    internal SapActionGrant()
    {
    }

    private volatile bool _valid = true;

    internal bool IsValid => _valid;

    internal void Revoke() => _valid = false;
}

/// <summary>"SAP session busy (server round trip)": the session's <c>Busy</c> was true, nothing was called (SPEC-PHASE6 §11.3).</summary>
public sealed class SapBusyException(string message) : TimeoutException(message);

/// <summary>Maps COM failures to the driver-neutral exceptions (ElementStale, AccessDenied, Timeout).</summary>
internal static class SapErrors
{
    /// <summary>The object or its server is gone (SAP GUI closed, session ended).</summary>
    public static bool IsGone(int hr) => unchecked((uint)hr) is
        0x80010108 // RPC_E_DISCONNECTED
        or 0x80010007 // RPC_E_SERVER_DIED
        or 0x80010012 // RPC_E_SERVER_DIED_DNE
        or 0x800706BA // RPC_S_SERVER_UNAVAILABLE
        or 0x800706BE // RPC_S_CALL_FAILED
        or 0x800706BF // RPC_S_CALL_FAILED_DNE
        or 0x800401FD // CO_E_OBJNOTCONNECTED
        or 0x80004005; // E_FAIL (a component that is no longer part of the screen)

    /// <summary>SAP GUI refused the call because it is busy (no message filter: rarely seen, still a timeout).</summary>
    public static bool IsBusy(int hr) => unchecked((uint)hr) is 0x80010001 or 0x8001010A; // RPC_E_CALL_REJECTED, RPC_E_SERVERCALL_RETRYLATER

    public static bool IsMissingMember(int hr) => unchecked((uint)hr) is 0x80020003 or 0x80020006; // DISP_E_MEMBERNOTFOUND, DISP_E_UNKNOWNNAME

    public static bool IsAccessDenied(int hr) => unchecked((uint)hr) == 0x80070005;

    public static Exception ToException(SapComException ex) =>
        IsAccessDenied(ex.HResult32)
            ? new ElementAccessDeniedException($"SAP GUI denied the scripting call {ex.Member} (0x{ex.HResult32:X8}).")
            : IsBusy(ex.HResult32)
                ? new SapBusyException($"SAP GUI is busy and rejected {ex.Member} (0x{ex.HResult32:X8}).")
                : new ElementStaleException($"The SAP element is no longer available ({ex.Member}: 0x{ex.HResult32:X8}). Query the tree again.");
}
