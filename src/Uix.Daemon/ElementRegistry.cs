namespace Uix.Daemon;

/// <summary>
/// Maps opaque <c>elementId</c>s (<c>"e:42"</c>) to native elements (CLAUDE.md invariant 6).
/// <list type="bullet">
/// <item>Strictly bounded LRU: the registry never holds more than <see cref="Capacity"/> entries; registering a new
/// element evicts the least recently used one. Evicted and removed entries drop every reference to the native
/// element, so its COM proxy can be released by the runtime.</item>
/// <item>One id per element identity (UIA RuntimeId): re-finding an element returns the same id.</item>
/// <item>Ids are never reused. An evicted, removed or never issued id is simply unknown → <c>ElementStale</c>.</item>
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
        lock (_gate)
        {
            if (_byIdentity.TryGetValue(identityKey, out var existing))
            {
                existing.Value.Element = element; // refresh the native reference
                Touch(existing);
                return existing.Value.Id;
            }

            while (_byId.Count >= Capacity && _lru.Last is { } oldest)
            {
                RemoveNode(oldest);
                _evicted++;
            }

            var id = $"{IdPrefix}{++_next}";
            var node = _lru.AddFirst(new Entry(id, identityKey, element));
            _byId[id] = node;
            _byIdentity[identityKey] = node;
            return id;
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
        lock (_gate)
        {
            if (!_byId.TryGetValue(elementId, out var node))
            {
                return false;
            }

            RemoveNode(node);
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byId.Clear();
            _byIdentity.Clear();
            _lru.Clear();
        }
    }

    private void RemoveNode(LinkedListNode<Entry> node)
    {
        _lru.Remove(node);
        _byId.Remove(node.Value.Id);
        _byIdentity.Remove(node.Value.IdentityKey);
        node.Value.Element = null;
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
    }
}
