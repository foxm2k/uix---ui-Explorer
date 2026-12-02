using System.Globalization;
using Uix.Driver.Java.Jab;

namespace Uix.Driver.Java;

/// <summary>
/// A known Java object (SPEC-PHASE3 §3.3, §8): the one reference the driver keeps for it and its identity. JNI hands out a new
/// reference for every call, so the same object is recognised with <c>isSameObject</c> (<see cref="JavaObjectTable"/>).
/// <see cref="Reference"/> is only used on the call thread and only while not <see cref="Released"/>; the table releases it on that
/// thread, between jobs, so a job never sees it disappear (no use after release).
/// </summary>
internal sealed class JavaObject
{
    internal JavaObject(int vmId, long reference, string identity, long window, string pathKey, string role, string name)
    {
        VmId = vmId;
        Reference = reference;
        Identity = identity;
        Window = window;
        PathKey = pathKey;
        Role = role;
        Name = name;
    }

    public int VmId { get; }

    /// <summary>The JNI reference (call thread only).</summary>
    public long Reference { get; }

    /// <summary><c>j&lt;vmId&gt;:&lt;n&gt;</c>, unique for the life of the daemon.</summary>
    public string Identity { get; }

    /// <summary>Top-level window of the object's tree when it was last seen.</summary>
    public long Window { get; internal set; }

    /// <summary>Child indices from the top-level context (<c>""</c> = the root itself, <c>"0/2"</c>, …) when last seen.</summary>
    public string PathKey { get; internal set; }

    public string Role { get; }

    /// <summary>The accessible name when the object was created (structural identity, see <see cref="JavaObjectTable"/>).</summary>
    public string Name { get; }

    /// <summary>Registered handles that use it (guarded by the table).</summary>
    internal int Pins { get; set; }

    internal bool WasPinned { get; set; }

    internal long LastUsed { get; set; }

    /// <summary>Set on the call thread when the reference was given back.</summary>
    public bool Released { get; internal set; }

    internal string Bucket { get; set; } = "";

    public override string ToString() => $"{Identity} {Role} @{PathKey}";
}

/// <summary>
/// Canonicalization table of the Java driver (SPEC-PHASE3 §8): one <see cref="JavaObject"/> per Java object, found through a bucket
/// of <c>(vm, window, path from the top-level context, role)</c> and confirmed with <c>isSameObject</c>; a registered object that moved
/// (other path) is found among the pinned objects of the same VM and role. Swing creates a <b>new</b> accessible object on every call
/// for list, combo-box and table cells (<c>AccessibleJListChild</c>, …), which <c>isSameObject</c> never confirms: an object of the
/// bucket with the same name that still sits at the same index of its parent counts as the same element then (structural identity,
/// like an MSAA path). A component that was replaced at the same place is detached (<c>indexInParent</c> −1) and gets a new object.
/// Lifetime (CLAUDE.md invariant 15):
/// <list type="bullet">
/// <item>Registered handles <b>pin</b> their object (<see cref="TryPin"/>/<see cref="Unpin"/>, any thread, never blocks).</item>
/// <item>The call thread releases unpinned objects in <see cref="Sweep"/>: shortly after the last handle was released
/// (<see cref="JavaOptions.ReleaseDelay"/>), objects that were never registered once they were unused for
/// <see cref="JavaOptions.UnpinnedLifetime"/> (search results are registered right after the search, generator chains stay
/// comparable), everything on shutdown.</item>
/// </list>
/// </summary>
internal sealed class JavaObjectTable(JavaOptions options)
{
    /// <summary>Pinned objects compared at most when the bucket of an object has no match (moved registered elements).</summary>
    private const int MaxMovedChecks = 16;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<JavaObject>> _buckets = new(StringComparer.Ordinal);
    private readonly HashSet<JavaObject> _all = [];
    private readonly HashSet<JavaObject> _pinned = [];
    private readonly List<JavaObject> _touched = []; // call thread only
    private long _next;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _all.Count;
            }
        }
    }

    public int PinnedCount
    {
        get
        {
            lock (_gate)
            {
                return _pinned.Count;
            }
        }
    }

    /// <summary>
    /// The known object for a transient <paramref name="reference"/> of <paramref name="session"/>, or a new one that adopts it
    /// (call thread). The caller keeps using <paramref name="reference"/> for the rest of its job either way.
    /// </summary>
    public JavaObject Canonicalize(JabSession session, int vm, long window, string pathKey, string role, string name, int indexInParent, long reference)
    {
        var bucket = string.Create(CultureInfo.InvariantCulture, $"{vm}|{window:X}|{pathKey}|{role}");
        JavaObject[] candidates;
        lock (_gate)
        {
            candidates = _buckets.TryGetValue(bucket, out var list) ? [.. list.Where(o => !o.Released)] : [];
        }

        foreach (var known in candidates)
        {
            if (session.IsSame(vm, known.Reference, reference))
            {
                Touch(known);
                return known;
            }
        }

        // Structural identity: Swing's per-call cell objects (same place, same name, the old object still attached there under the
        // same parent). Checked before the moved scan: cells never pass isSameObject, so they would pay for it on every search.
        foreach (var known in candidates)
        {
            if (known.Name == name && indexInParent >= 0 && session.Info(vm, known.Reference) is { IndexInParent: var index } && index == indexInParent &&
                SameParent(session, vm, known.Reference, reference))
            {
                Touch(known);
                return known;
            }
        }

        JavaObject[] moved;
        lock (_gate)
        {
            moved = [.. _pinned.Where(o => o.VmId == vm && o.Role == role && !o.Released && o.Bucket != bucket).Take(MaxMovedChecks)];
        }

        foreach (var known in moved)
        {
            if (session.IsSame(vm, known.Reference, reference))
            {
                lock (_gate)
                {
                    RemoveFromBucket(known);
                    (known.Window, known.PathKey) = (window, pathKey);
                    AddToBucket(known, bucket);
                    known.LastUsed = Environment.TickCount64;
                }

                _touched.Add(known);
                return known;
            }
        }

        session.Adopt(vm, reference);
        var created = new JavaObject(vm, reference, string.Create(CultureInfo.InvariantCulture, $"j{vm}:{Interlocked.Increment(ref _next)}"), window, pathKey, role, name)
        {
            LastUsed = Environment.TickCount64,
        };
        lock (_gate)
        {
            _all.Add(created);
            AddToBucket(created, bucket);
        }

        _touched.Add(created);
        return created;
    }

    /// <summary>Whether two references have the same parent (call thread; the parent references are released at once).</summary>
    private static bool SameParent(JabSession session, int vm, long first, long second)
    {
        var a = session.Parent(vm, first);
        var b = session.Parent(vm, second);
        try
        {
            return a != 0 && b != 0 && session.IsSame(vm, a, b);
        }
        finally
        {
            session.Release(vm, a);
            session.Release(vm, b);
        }
    }

    /// <summary>Marks an object as used (call thread); <see cref="Settle"/> stamps it again when the job has ended.</summary>
    public void Touch(JavaObject known)
    {
        lock (_gate)
        {
            known.LastUsed = Environment.TickCount64;
        }

        _touched.Add(known);
    }

    /// <summary>
    /// Call thread, before each maintenance pass: everything the last job touched counts as used <i>now</i>, at the end of the job.
    /// A long search touches its first results early; without this, a sweep right after the job could release an object that was
    /// registered before (shorter delay) before the router registers it again.
    /// </summary>
    public void Settle()
    {
        if (_touched.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            var now = Environment.TickCount64;
            foreach (var known in _touched)
            {
                known.LastUsed = now;
            }
        }

        _touched.Clear();
    }

    /// <summary>A registered handle starts using the object; <c>false</c> if it was released already (the handle is stale).</summary>
    public bool TryPin(JavaObject known)
    {
        lock (_gate)
        {
            if (known.Released)
            {
                return false;
            }

            if (known.Pins++ == 0)
            {
                _pinned.Add(known);
            }

            known.WasPinned = true;
            known.LastUsed = Environment.TickCount64;
            return true;
        }
    }

    /// <summary>A registered handle is dropped; the object is released by the next sweep after <see cref="JavaOptions.ReleaseDelay"/>.</summary>
    public void Unpin(JavaObject known)
    {
        lock (_gate)
        {
            if (known.Pins > 0 && --known.Pins == 0)
            {
                _pinned.Remove(known);
                known.LastUsed = Environment.TickCount64;
            }
        }
    }

    /// <summary>
    /// Releases objects nobody uses (call thread, between jobs): unpinned ones after their delay, the least recently used unpinned ones
    /// beyond <see cref="JavaOptions.MaxObjects"/>, and with <paramref name="all"/> every object (shutdown).
    /// </summary>
    public int Sweep(JabSession session, bool all)
    {
        List<JavaObject> victims;
        lock (_gate)
        {
            var now = Environment.TickCount64;
            var chosen = _all.Where(o => all || (o.Pins == 0 && now - o.LastUsed >= Delay(o))).ToHashSet();
            var excess = _all.Count - chosen.Count - options.MaxObjects;
            if (excess > 0)
            {
                chosen.UnionWith(_all.Where(o => o.Pins == 0 && !chosen.Contains(o) && now - o.LastUsed >= 1000).OrderBy(o => o.LastUsed).Take(excess));
            }

            victims = [.. chosen];

            foreach (var victim in victims)
            {
                victim.Released = true;
                _all.Remove(victim);
                _pinned.Remove(victim);
                RemoveFromBucket(victim);
            }
        }

        foreach (var victim in victims)
        {
            session.ReleaseOwned(victim.VmId, victim.Reference);
        }

        return victims.Count;
    }

    private long Delay(JavaObject known) =>
        (long)(known.WasPinned ? options.ReleaseDelay : options.UnpinnedLifetime).TotalMilliseconds;

    private void AddToBucket(JavaObject known, string bucket)
    {
        known.Bucket = bucket;
        if (!_buckets.TryGetValue(bucket, out var list))
        {
            _buckets[bucket] = list = [];
        }

        list.Add(known);
    }

    private void RemoveFromBucket(JavaObject known)
    {
        if (_buckets.TryGetValue(known.Bucket, out var list))
        {
            list.Remove(known);
            if (list.Count == 0)
            {
                _buckets.Remove(known.Bucket);
            }
        }
    }
}
