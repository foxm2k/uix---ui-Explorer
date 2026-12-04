using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Daemon.Events;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests.Fakes;

/// <summary>
/// A mutable element tree for <c>tree.watch</c> (S24): elements with children, per-element event subscriptions that tests fire by
/// hand, pins, stale and hanging elements. Everything that is not about watching goes to a <see cref="FakeElementService"/>.
/// </summary>
internal sealed class FakeWatchElements : IElementService
{
    private readonly FakeElementService _inner = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (NodeSummary Node, List<string> Children)> _nodes = [];

    public FakeWatchElements()
    {
        Set("e:1", "Desktop", "pane", children: ["e:2"]);
        Set("e:2", "Fake App", "window", children: ["e:10", "e:11", "e:12"]);
        Set("e:10", "Eintrag 1", "list-item");
        Set("e:11", "Eintrag 2", "list-item");
        Set("e:12", "Eintrag 3", "list-item");
    }

    /// <summary>Elements that offer events (default: all except the desktop <c>e:1</c>).</summary>
    public Func<string, bool> Events { get; set; } = id => id != "e:1";

    /// <summary>Group (top-level window) per element (default: one group <c>w1</c>).</summary>
    public Func<string, string> GroupOf { get; set; } = _ => "w1";

    /// <summary>Elements whose capture waits for this gate (a hung target); completing it releases them.</summary>
    public ConcurrentDictionary<string, TaskCompletionSource> Hang { get; } = new();

    public ConcurrentDictionary<string, int> Pins { get; } = new();

    public ConcurrentQueue<FakeSubscription> Subscriptions { get; } = new();

    public int Captures => Volatile.Read(ref _captures);

    private int _captures;

    public int LiveSubscriptions => Subscriptions.Count(s => !s.Disposed);

    public DriverRegistry Drivers => _inner.Drivers;

    public void Set(string id, string name, string role = "list-item", IReadOnlyList<string>? children = null, Rect? rect = null)
    {
        lock (_gate)
        {
            var node = new NodeSummary
            {
                ElementId = id, Tech = "uia", Role = role, Name = name, Pid = 4242, Process = "fake.exe", Rect = rect ?? new Rect(0, 0, 10, 10), IsOffscreen = false,
            };
            _nodes[id] = (node, children?.ToList() ?? (_nodes.TryGetValue(id, out var old) ? old.Children : []));
        }
    }

    public void Rename(string id, string name)
    {
        lock (_gate)
        {
            var (node, children) = _nodes[id];
            _nodes[id] = (node with { Name = name }, children);
        }
    }

    public void AddChild(string parent, string id, string name)
    {
        Set(id, name);
        lock (_gate)
        {
            _nodes[parent].Children.Add(id);
        }
    }

    public void RemoveElement(string id)
    {
        lock (_gate)
        {
            _nodes.Remove(id);
            foreach (var (_, children) in _nodes.Values)
            {
                children.Remove(id);
            }
        }
    }

    /// <summary>Fires the live subscriptions of an element (as a driver's event thread would).</summary>
    public void Fire(string id, int times = 1)
    {
        foreach (var subscription in Subscriptions.Where(s => s.ElementId == id && !s.Disposed && s.IsAlive))
        {
            for (var i = 0; i < times; i++)
            {
                subscription.OnEvent();
            }
        }
    }

    public Task<WatchTarget> PrepareWatchAsync(string elementId, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        Summary(elementId);
        FakeSubscription? subscription = null;
        if (events && Events(elementId))
        {
            subscription = new FakeSubscription(elementId, onEvent);
            Subscriptions.Enqueue(subscription);
        }

        return Task.FromResult(new WatchTarget(GroupOf(elementId), subscription));
    }

    public async Task<WatchState> CaptureWatchStateAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _captures);
        if (Hang.TryGetValue(elementId, out var gate))
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        lock (_gate)
        {
            var node = Summary(elementId);
            var children = _nodes[elementId].Children.Select(c => WatchFingerprint.Of(c, _nodes[c].Node)).ToArray();
            return new WatchState(node, children);
        }
    }

    public bool Pin(string elementId)
    {
        lock (_gate)
        {
            if (!_nodes.ContainsKey(elementId))
            {
                return false;
            }
        }

        Pins.AddOrUpdate(elementId, 1, (_, n) => n + 1);
        return true;
    }

    public void Unpin(string elementId) => Pins.AddOrUpdate(elementId, 0, (_, n) => n - 1);

    public int PinCount => Pins.Values.Sum();

    public Task<NodeSummary> DescribeAsync(string elementId, CancellationToken cancellationToken) => Task.FromResult(Summary(elementId));

    public Task<ChildrenPage> GetChildrenAsync(string elementId, TreeView view, int offset, int limit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var all = _nodes.TryGetValue(elementId, out var entry)
                ? entry.Children.Select(c => _nodes[c].Node).ToArray()
                : throw new ElementStaleException($"{elementId} is gone");
            return Task.FromResult(new ChildrenPage(all.Skip(offset).Take(limit).ToArray(), all.Length));
        }
    }

    public Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken) => _inner.FromPointAsync(x, y, cancellationToken);

    public Task<IReadOnlyList<NodeSummary>> GetRootsAsync(TreeView view, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<NodeSummary>>([Summary("e:1")]);

    public Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, TreeView view, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<NodeSummary>>([Summary(elementId)]);

    public Task<ElementPropertiesResult> GetPropertiesAsync(string elementId, CancellationToken cancellationToken) =>
        _inner.GetPropertiesAsync(elementId, cancellationToken);

    public NodeSummary Register(INode node) => _inner.Register(node);

    public Task<INode> ResolveNodeAsync(string elementId, CancellationToken cancellationToken) => _inner.ResolveNodeAsync(elementId, cancellationToken);

    private NodeSummary Summary(string elementId)
    {
        lock (_gate)
        {
            return _nodes.TryGetValue(elementId, out var entry) ? entry.Node : throw new ElementStaleException($"{elementId} is gone");
        }
    }
}

internal sealed class FakeSubscription(string elementId, Action onEvent) : IWatchSubscription
{
    public string ElementId { get; } = elementId;

    public Action OnEvent { get; } = onEvent;

    public bool Disposed { get; private set; }

    /// <summary>Tests set it to false to simulate handlers that ended on their own.</summary>
    public bool Alive { get; set; } = true;

    public bool IsAlive => Alive && !Disposed;

    /// <summary>Tests set it to false to simulate a hung target (<see cref="IWatchSubscription.IsRespondingAsync"/>).</summary>
    public bool Responding { get; set; } = true;

    public Task<bool> IsRespondingAsync(CancellationToken cancellationToken) => Task.FromResult(Responding);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeWatchClient(int id = 1) : IWatchClient
{
    public int Id { get; } = id;

    public ConcurrentQueue<TreeChangedNotification> Notifications { get; } = new();

    public IReadOnlyList<TreeChange> Changes => Notifications.SelectMany(n => n.Changes).ToArray();

    public Task NotifyTreeChangedAsync(TreeChangedNotification notification)
    {
        Notifications.Enqueue(notification);
        return Task.CompletedTask;
    }
}
