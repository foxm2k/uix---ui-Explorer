namespace Uix.Daemon;

/// <summary>
/// Maps opaque <c>elementId</c>s to native elements (CLAUDE.md invariant 6). Bounded LRU.
/// S1: registration and lookup only; stale detection follows in S2.
/// </summary>
public sealed class ElementRegistry(int capacity = 10_000)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byId = [];
    private readonly Dictionary<string, LinkedListNode<Entry>> _byIdentity = [];
    private readonly LinkedList<Entry> _lru = new();
    private long _next;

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

            var id = $"e:{++_next}";
            var node = _lru.AddFirst(new Entry(id, identityKey, element));
            _byId[id] = node;
            _byIdentity[identityKey] = node;

            while (_byId.Count > capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _byId.Remove(oldest.Value.Id);
                _byIdentity.Remove(oldest.Value.IdentityKey);
            }

            return id;
        }
    }

    public bool TryGet(string elementId, out object? element)
    {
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

        public object Element { get; set; } = element;
    }
}
