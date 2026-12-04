namespace Uix.Daemon;

/// <summary>
/// Maps opaque <c>elementId</c>s (<c>"e:42"</c>) to native elements (CLAUDE.md invariant 6).
/// <list type="bullet">
/// <item>Strictly bounded LRU: the registry never holds more than <see cref="Capacity"/> entries; registering a new
/// element evicts the least recently used one. Evicted and removed entries drop every reference to the native
/// element, so its COM proxy can be released by the runtime.</item>
/// <item>One id per element identity (UIA RuntimeId): re-finding an element returns the same id.</item>
/// <item>Ids are never reused. An evicted, removed or never issued id is simply unknown → <c>ElementStale</c>.</item>
/// <item>Pinned entries (<see cref="Pin"/>, watched elements of <c>tree.watch</c>) are never evicted; <see cref="Remove"/> still drops them.</item>
/// <item>Native handles that implement <see cref="Elements.IReleasableHandle"/> are retained when stored and released when their
/// entry is evicted, removed, cleared or replaced by a new handle of the same identity – outside the lock (SPEC-PHASE3 §3.3).</item>
/// </list>
/// Thread-safe.
/// </summary>
public sealed class ElementRegistry
{
    public const int DefaultCapacity = 4096;
    private const string IdPrefix = "e:";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byId = [];
    private readonly Dictionary<string, LinkedListNode<Entry>> _byIdentity = [];
    private readonly LinkedList<Entry> _lru = new();
    private long _next;
    private long _evicted;

    public ElementRegistry(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _byId.Count;
            }
        }
    }

    /// <summary>Number of entries dropped because the capacity was reached.</summary>
    public long Evicted => Interlocked.Read(ref _evicted);

    /// <summary>True for strings of the form <c>e:&lt;positive number&gt;</c>.</summary>
    public static bool IsWellFormed(string? elementId) =>
        elementId is not null &&
        elementId.StartsWith(IdPrefix, StringComparison.Ordinal) &&
        long.TryParse(elementId.AsSpan(IdPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) &&
        n > 0;

    /// <summary>Returns the existing id for this identity or registers a new one.</summary>
    public string Register(string identityKey, object element)
    {
        ArgumentNullException.ThrowIfNull(identityKey);
        ArgumentNullException.ThrowIfNull(element);
        var released = new List<object?>();
        try
        {
            lock (_gate)
            {
                if (_byIdentity.TryGetValue(identityKey, out var existing))
                {
                    // Value equality: the router wraps handles in records, so the same handle in a new wrapper is no replacement.
                    // An equal element keeps the stored one: it may hold a bound native reference (MSAA) that the new, equal
                    // handle does not, and dropping it without a release would leak that reference until its lane ends.
                    if (!Equals(existing.Value.Element, element))
                    {
                        if (existing.Value.Element is { } previous)
                        {
                            released.Add(previous);
                        }

                        existing.Value.Element = element; // refresh the native reference
                        Retain(element);
                    }

                    Touch(existing);
                    return existing.Value.Id;
                }

                while (_byId.Count >= Capacity && OldestUnpinned() is { } oldest)
                {
                    released.Add(RemoveNode(oldest));
                    _evicted++;
                }

                var id = $"{IdPrefix}{++_next}";
                Retain(element);
                var node = _lru.AddFirst(new Entry(id, identityKey, element));
                _byId[id] = node;
                _byIdentity[identityKey] = node;
                return id;
            }
        }
        finally
        {
            ReleaseAll(released);
        }
    }

    /// <summary>Keeps an entry from eviction (counted: every <see cref="Pin"/> needs one <see cref="Unpin"/>); <c>false</c> if the id is unknown.</summary>
    public bool Pin(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        lock (_gate)
        {
            if (!_byId.TryGetValue(elementId, out var node))
            {
                return false;
            }

            node.Value.Pins++;
            Touch(node);
            return true;
        }
    }

    /// <summary>Releases one pin; unknown ids are ignored.</summary>
    public void Unpin(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        lock (_gate)
        {
            if (_byId.TryGetValue(elementId, out var node) && node.Value.Pins > 0)
            {
                node.Value.Pins--;
            }
        }
    }

    /// <summary>Number of pinned entries (diagnostics, tests).</summary>
    public int PinnedCount
    {
        get
        {
            lock (_gate)
            {
                return _lru.Count(e => e.Pins > 0);
            }
        }
    }

    public bool TryGet(string elementId, out object? element)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        lock (_gate)
        {
            if (_byId.TryGetValue(elementId, out var node))
            {
                Touch(node);
                element = node.Value.Element;
                return true;
            }

            element = null;
            return false;
        }
    }

    /// <summary>Forgets an element (e.g. after it turned out to be stale). Unknown ids are ignored.</summary>
    public bool Remove(string elementId)
    {
        ArgumentNullException.ThrowIfNull(elementId);
        object? released;
        lock (_gate)
        {
            if (!_byId.TryGetValue(elementId, out var node))
            {
                return false;
            }

            released = RemoveNode(node);
        }

        ReleaseAll([released]);
        return true;
    }

    public void Clear()
    {
        List<object?> released;
        lock (_gate)
        {
            released = _lru.Select(e => e.Element).ToList();
            _byId.Clear();
            _byIdentity.Clear();
            _lru.Clear();
        }

        ReleaseAll(released);
    }

    /// <returns>The dropped native element (to release outside the lock).</returns>
    private object? RemoveNode(LinkedListNode<Entry> node)
    {
        _lru.Remove(node);
        _byId.Remove(node.Value.Id);
        _byIdentity.Remove(node.Value.IdentityKey);
        var element = node.Value.Element;
        node.Value.Element = null;
        return element;
    }

    /// <summary>
    /// The registry stores a handle (inside the lock, so a concurrent removal releases it only afterwards); must not block. A failing
    /// retain never breaks the registry (the driver treats the handle as stale then).
    /// </summary>
    private static void Retain(object element)
    {
        if (element is Elements.IReleasableHandle releasable)
        {
            try
            {
                releasable.Retain();
            }
            catch (Exception)
            {
                // best effort
            }
        }
    }

    /// <summary>Releases dropped handles; a failing release never breaks the registry.</summary>
    private static void ReleaseAll(IEnumerable<object?> elements)
    {
        foreach (var element in elements)
        {
            if (element is Elements.IReleasableHandle releasable)
            {
                try
                {
                    releasable.Release();
                }
                catch (Exception)
                {
                    // best effort: the handle is gone from the registry either way
                }
            }
        }
    }

    /// <summary>The least recently used entry that is not pinned; <c>null</c> if all are (the registry then grows beyond its capacity).</summary>
    private LinkedListNode<Entry>? OldestUnpinned()
    {
        for (var node = _lru.Last; node is not null; node = node.Previous)
        {
            if (node.Value.Pins == 0)
            {
                return node;
            }
        }

        return null;
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        if (node != _lru.First)
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
        }
    }

    private sealed class Entry(string id, string identityKey, object element)
    {
        public string Id { get; } = id;

        public string IdentityKey { get; } = identityKey;

        public object? Element { get; set; } = element;

        public int Pins { get; set; }
    }
}
