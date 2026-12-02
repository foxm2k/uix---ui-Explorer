using System.Collections.Concurrent;
using System.Diagnostics;
using Uix.Core.Drivers;
using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows.Threading;
using Windows.Win32;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa;

/// <summary>Counters for leak and thread checks (tests, <c>element.properties</c> diagnostics).</summary>
public sealed class MsaaDiagnostics
{
    private long _live;
    private long _released;
    private long _wrongThread;
    private long _contexts;

    /// <summary>COM references held for registered elements, over all STA lanes (abandoned workers included).</summary>
    public long LiveReferences => Interlocked.Read(ref _live);

    /// <summary>References released so far (always on their own STA thread).</summary>
    public long Released => Interlocked.Read(ref _released);

    /// <summary>Releases attempted from a thread that does not own the reference; skipped, must stay 0 (invariant 15).</summary>
    public long WrongThreadReleases => Interlocked.Read(ref _wrongThread);

    /// <summary>STA contexts (worker apartments) currently alive.</summary>
    public long Contexts => Interlocked.Read(ref _contexts);

    internal void Tracked() => Interlocked.Increment(ref _live);

    internal void Untracked()
    {
        Interlocked.Decrement(ref _live);
        Interlocked.Increment(ref _released);
    }

    internal void WrongThread() => Interlocked.Increment(ref _wrongThread);

    internal void ContextCreated() => Interlocked.Increment(ref _contexts);

    internal void ContextDisposed() => Interlocked.Decrement(ref _contexts);
}

/// <summary>
/// The COM apartment of one STA worker (ARCHITECTURE §6.4): it initialises COM on the worker thread and owns every
/// <c>IAccessible</c> reference that registered elements keep (<see cref="MsaaHandle"/>). References are released only here, on
/// this thread: directly, via the release queue that other threads fill (drained at the start of every call on the lane), or all
/// at once when the worker ends (idle lane closed, abandoned worker returned, shutdown). CLAUDE.md invariant 15.
/// </summary>
internal sealed unsafe class MsaaContext : IDisposable
{
    private readonly MsaaDiagnostics _diagnostics;
    private readonly Dictionary<long, nint> _live = [];
    private readonly ConcurrentQueue<long> _releases = new();
    private readonly bool _uninitialize;
    private long _nextRef;
    private int _liveCount;
    private int _wakePending;
    private volatile bool _disposed;
    private Microsoft.Win32.SafeHandles.SafeFileHandle? _process;

    public MsaaContext(MsaaDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
        OwnerThreadId = Environment.CurrentManagedThreadId;
        var hr = PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED);
        if (hr.Failed)
        {
            throw new InvalidOperationException($"MSAA worker could not enter an STA (0x{(int)hr:X8}).");
        }

        _uninitialize = true; // S_OK or S_FALSE: one CoUninitialize balances it
        diagnostics.ContextCreated();
    }

    public int OwnerThreadId { get; }

    /// <summary>The lane this apartment serves (set on its first call; releases of its references are woken there).</summary>
    public WorkerLane? Lane { get; set; }

    /// <summary>References held (thread-safe read; the pool keeps the lane alive while it is &gt; 0).</summary>
    public int LiveCount => Volatile.Read(ref _liveCount);

    public bool IsDisposed => _disposed;

    /// <summary>
    /// References that registered elements still use (kept minus queued for release). The pool keeps the lane open while this
    /// is true; queued releases alone do not keep it open – closing the lane releases them on this thread anyway.
    /// </summary>
    public bool HasActiveReferences => LiveCount > _releases.Count;

    /// <summary>
    /// The pool's keep-alive (SPEC-PHASE3 §7: no idle cleanup while the registry holds elements of the lane): references in use
    /// <b>and</b> the target process still running. References into an exited process are dead anyway; closing the lane releases
    /// them on this thread and frees the lane for other processes (review S16). Thread-safe, cheap (one wait with timeout 0).
    /// </summary>
    public bool KeepAlive => HasActiveReferences && TargetAlive();

    private bool TargetAlive()
    {
        if (Lane is not { IsDesktop: false } lane)
        {
            return true;
        }

        var process = Volatile.Read(ref _process);
        if (process is null)
        {
            var opened = PInvoke.OpenProcess_SafeHandle(Windows.Win32.System.Threading.PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, (uint)lane.ProcessId);
            if (opened.IsInvalid)
            {
                opened.Dispose();
                return false; // gone (or not accessible: then its objects were not either)
            }

            process = Interlocked.CompareExchange(ref _process, opened, null) ?? opened;
            if (!ReferenceEquals(process, opened))
            {
                opened.Dispose();
            }
        }

        try
        {
            return PInvoke.WaitForSingleObject(process, 0) == Windows.Win32.Foundation.WAIT_EVENT.WAIT_TIMEOUT;
        }
        catch (ObjectDisposedException)
        {
            return false; // the context ended meanwhile
        }
    }

    /// <summary>Coalesces wake-ups for queued releases: only the first caller posts a drain to the lane.</summary>
    public bool TryBeginWake() => Interlocked.Exchange(ref _wakePending, 1) == 0;

    public void EndWake() => Volatile.Write(ref _wakePending, 0);

    /// <summary>Releases one kept reference right away (owner thread only).</summary>
    public void ReleaseNow(long id)
    {
        EnsureOwner();
        ReleaseOne(id);
    }

    /// <summary>Takes one additional reference to <paramref name="acc"/> and keeps it under a new id (owner thread only).</summary>
    public long Track(IAccessible* acc)
    {
        EnsureOwner();
        AccessibleCalls.AddRef(acc);
        var id = ++_nextRef;
        _live[id] = (nint)acc;
        Interlocked.Increment(ref _liveCount);
        _diagnostics.Tracked();
        return id;
    }

    /// <summary>A kept reference (owner thread only), <c>null</c> if it was released.</summary>
    public IAccessible* Get(long id)
    {
        EnsureOwner();
        return _live.TryGetValue(id, out var acc) ? (IAccessible*)acc : null;
    }

    /// <summary>Queues a reference for release on the owner thread (any thread). Ignored once the context is gone.</summary>
    public void EnqueueRelease(long id)
    {
        if (!_disposed)
        {
            _releases.Enqueue(id);
        }
    }

    /// <summary>Releases queued references (owner thread; at the start of every call on the lane).</summary>
    public void DrainReleases()
    {
        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            _diagnostics.WrongThread();
            return;
        }

        while (_releases.TryDequeue(out var id))
        {
            ReleaseOne(id);
        }
    }

    /// <summary>Releases everything still kept, on the owner thread, and leaves the apartment.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            // Never release COM references of an STA from another thread; the worker releases them when it ends.
            _diagnostics.WrongThread();
            return;
        }

        _disposed = true;
        while (_releases.TryDequeue(out _))
        {
        }

        foreach (var id in _live.Keys.ToArray())
        {
            ReleaseOne(id);
        }

        if (_uninitialize)
        {
            PInvoke.CoUninitialize();
        }

        Interlocked.Exchange(ref _process, null)?.Dispose();

        _diagnostics.ContextDisposed();
    }

    private void ReleaseOne(long id)
    {
        if (!_live.Remove(id, out var acc))
        {
            return;
        }

        try
        {
            AccessibleCalls.Release((IAccessible*)acc); // a dead server's proxy returns at once
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"msaa: release failed: {ex.Message}");
        }

        Interlocked.Decrement(ref _liveCount);
        _diagnostics.Untracked();
    }

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            _diagnostics.WrongThread();
            throw new InvalidOperationException("MSAA references may only be used on the STA lane that owns them.");
        }
    }
}

/// <summary>Temporary references of one call on the lane, released (on that thread) when the call ends.</summary>
internal sealed unsafe class ComScope : IDisposable
{
    private readonly List<nint> _owned = [];

    /// <summary>Takes ownership of a reference the caller received (no extra AddRef).</summary>
    public IAccessible* Own(IAccessible* acc)
    {
        if (acc is not null)
        {
            _owned.Add((nint)acc);
        }

        return acc;
    }

    public void Dispose()
    {
        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            try
            {
                AccessibleCalls.Release((IAccessible*)_owned[i]);
            }
            catch (Exception)
            {
                // best effort: the server is gone
            }
        }

        _owned.Clear();
    }
}

/// <summary>Maps COM failures to the driver-neutral exceptions (ElementStale, AccessDenied, Timeout).</summary>
internal static class MsaaErrors
{
    /// <summary>The object or its server is gone (disconnected, process ended, window destroyed, defunct child id).</summary>
    public static bool IsGone(int hr) => unchecked((uint)hr) is
        0x80010108 // RPC_E_DISCONNECTED
        or 0x80010007 // RPC_E_SERVER_DIED
        or 0x80010012 // RPC_E_SERVER_DIED_DNE
        or 0x800706BA // RPC_S_SERVER_UNAVAILABLE
        or 0x800706BE // RPC_S_CALL_FAILED
        or 0x800706BF // RPC_S_CALL_FAILED_DNE
        or 0x800401FD // CO_E_OBJNOTCONNECTED
        or 0x80070578 // ERROR_INVALID_WINDOW_HANDLE
        or 0x80070057; // E_INVALIDARG: the child id no longer exists

    public static bool IsAccessDenied(int hr) => unchecked((uint)hr) == 0x80070005;

    public static Exception ToException(int hr, string what) =>
        IsAccessDenied(hr)
            ? new ElementAccessDeniedException($"MSAA access to {what} was denied (0x{hr:X8}); the target may run with higher privileges.")
            : new ElementStaleException($"The MSAA element ({what}) is no longer available (0x{hr:X8}). Query the tree again.");
}
