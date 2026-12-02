namespace Uix.Driver.Java;

/// <summary>Reference and thread counters of the Java driver (leak checks in tests, CLAUDE.md invariant 15).</summary>
public sealed class JavaDiagnostics
{
    private long _transient;
    private long _owned;
    private long _released;
    private long _wrongThread;
    private long _busy;

    /// <summary>References held by running jobs right now (released when the job ends).</summary>
    public long TransientReferences => Interlocked.Read(ref _transient);

    /// <summary>References the canonicalization table holds (one per known Java object).</summary>
    public long OwnedReferences => Interlocked.Read(ref _owned);

    /// <summary>All references the driver holds; 0 after every handle was released and the table swept.</summary>
    public long LiveReferences => TransientReferences + OwnedReferences;

    /// <summary><c>releaseJavaObject</c> calls so far.</summary>
    public long Released => Interlocked.Read(ref _released);

    /// <summary>Bridge calls attempted outside the call thread (refused); must stay 0.</summary>
    public long WrongThreadCalls => Interlocked.Read(ref _wrongThread);

    /// <summary>How often a call exceeded its budget and the bridge was marked busy.</summary>
    public long BusyEvents => Interlocked.Read(ref _busy);

    internal void TransientAcquired() => Interlocked.Increment(ref _transient);

    internal void TransientReleased()
    {
        Interlocked.Decrement(ref _transient);
        Interlocked.Increment(ref _released);
    }

    internal void Adopted()
    {
        Interlocked.Decrement(ref _transient);
        Interlocked.Increment(ref _owned);
    }

    internal void OwnedReleased()
    {
        Interlocked.Decrement(ref _owned);
        Interlocked.Increment(ref _released);
    }

    internal void WrongThread() => Interlocked.Increment(ref _wrongThread);

    internal void BecameBusy() => Interlocked.Increment(ref _busy);
}
