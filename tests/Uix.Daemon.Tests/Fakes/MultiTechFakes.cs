using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Fakes;

/// <summary>
/// S14: an <see cref="IInspectionDriver"/> over a <see cref="FakeNode"/> tree and its selector driver (<see cref="FakeDriver"/> as
/// host, <see cref="FakeForeignDriver"/> as foreign driver). Hit tests return the deepest node whose rectangle contains the point.
/// </summary>
internal sealed class FakeInspectionDriver(IDriver selectorDriver, FakeNode root) : IInspectionDriver
{
    public string Tech => selectorDriver.Tech;

    public IDriver SelectorDriver => selectorDriver;

    /// <summary>See <see cref="IInspectionDriver.CanClaimPrimary"/> (S15: CDP only supplements).</summary>
    public bool CanClaimPrimary { get; set; } = true;

    /// <summary>Claim per window (foreign drivers); default none.</summary>
    public Func<WindowInfo, WindowClaim>? Claim { get; set; }

    public ConcurrentQueue<long> ClaimCalls { get; } = new();

    /// <summary>Thrown by <see cref="FromPointAsync"/> (e.g. an endpoint that went away).</summary>
    public Exception? FromPointFailure { get; set; }

    /// <summary>Nodes reported as vanished (<see cref="ElementStaleException"/>).</summary>
    public HashSet<FakeNode> Stale { get; } = [];

    /// <summary>
    /// Set: handles are <see cref="IReleasableHandle"/>s that log their release here (like Java Access Bridge references).
    /// </summary>
    public ConcurrentQueue<string>? Released { get; set; }

    /// <summary>With <see cref="Released"/>: one handle per node for its lifetime (canonical) instead of a new one per call.</summary>
    public bool CanonicalHandles { get; set; }

    private readonly ConcurrentDictionary<FakeNode, ReleasableFakeHandle> _canonical = new();

    /// <summary>Overrides <see cref="IInspectionDriver.Status"/> (e.g. a driver that is not ready).</summary>
    public DriverStatus? StatusOverride { get; set; }

    public DriverStatus Status => StatusOverride ?? new DriverStatus
    {
        Tech = Tech,
        State = selectorDriver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
        Detail = selectorDriver.Availability.Reason,
    };

    public Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) => Task.FromResult(Inspected(root));

    /// <summary>Delay of <see cref="GetChildrenAsync"/> (a slow foreign part of a snapshot); honours the token.</summary>
    public TimeSpan ChildrenDelay { get; set; }

    /// <summary><see cref="GetSubtreeAsync"/> reports a shallow read (like UIA below the desktop).</summary>
    public bool ShallowSubtree { get; set; }

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken)
    {
        if (ChildrenDelay > TimeSpan.Zero)
        {
            await Task.Delay(ChildrenDelay, cancellationToken).ConfigureAwait(false);
        }

        return Live(handle).Children.Select(Inspected).ToArray();
    }

    public async Task<SnapshotSubtree> GetSubtreeAsync(object handle, bool includeOffscreen, CancellationToken cancellationToken) =>
        (await InspectionSnapshots.WalkAsync(this, handle, includeOffscreen, cancellationToken).ConfigureAwait(false)) with { Shallow = ShallowSubtree };

    public Task<IReadOnlyList<InspectedNode>> GetPathAsync(object handle, TreeView view, CancellationToken cancellationToken)
    {
        var path = new List<InspectedNode>();
        for (var node = Live(handle); node is not null; node = node.Parent)
        {
            path.Add(Inspected(node));
        }

        path.Reverse();
        return Task.FromResult<IReadOnlyList<InspectedNode>>(path);
    }

    public Task<InspectedNode> DescribeAsync(object handle, CancellationToken cancellationToken) => Task.FromResult(Inspected(Live(handle)));

    public Task<ElementPropertiesResult> GetPropertiesAsync(object handle, CancellationToken cancellationToken) =>
        Task.FromResult(new ElementPropertiesResult
        {
            Properties = [new Property { Name = "Role", Value = Live(handle).Role, ValueType = PropertyValueType.String }],
            Patterns = [],
        });

    /// <summary>Delay of <see cref="FromPointAsync"/> (a slow renderer); honours the token.</summary>
    public TimeSpan FromPointDelay { get; set; }

    public ConcurrentQueue<(int X, int Y)> FromPointCalls { get; } = new();

    public async Task<InspectedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        FromPointCalls.Enqueue((x, y));
        if (FromPointDelay > TimeSpan.Zero)
        {
            await Task.Delay(FromPointDelay, cancellationToken).ConfigureAwait(false);
        }

        if (FromPointFailure is { } failure)
        {
            throw failure;
        }

        var hit = root.Descendants().LastOrDefault(n => n.Bounds is { } b && x >= b.X && y >= b.Y && x < b.X + b.Width && y < b.Y + b.Height);
        return hit is null ? null : Inspected(hit);
    }

    public InspectedNode FromSelectorNode(INode node) => Inspected((FakeNode)node);

    public Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) => Task.FromResult<INode>(Live(handle));

    public Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken)
    {
        ClaimCalls.Enqueue(window.Handle);
        return Task.FromResult(Claim?.Invoke(window) ?? WindowClaim.None);
    }

    public Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InspectedNode>>(root.Children.Where(r => r.NativeWindow == windowHandle).Select(Inspected).ToArray());

    public Task<InspectedNode?> FromNativeWindowAsync(long windowHandle, CancellationToken cancellationToken) =>
        Task.FromResult(new[] { root }.Concat(root.Descendants()).FirstOrDefault(n => n.NativeWindow == windowHandle) is { } node ? Inspected(node) : null);

    private FakeNode Live(object handle)
    {
        var node = handle is ReleasableFakeHandle h ? h.Node : (FakeNode)handle;
        return Stale.Contains(node) ? throw new ElementStaleException($"{node.Role} vanished") : node;
    }

    private object HandleOf(FakeNode node) => Released is not { } log
        ? node
        : CanonicalHandles ? _canonical.GetOrAdd(node, n => new ReleasableFakeHandle(n, log)) : new ReleasableFakeHandle(node, log);

    private InspectedNode Inspected(FakeNode node) => new(node.Identity, HandleOf(node), new NodeSummary
    {
        ElementId = "",
        Tech = node.Tech,
        Role = node.Role,
        Name = node.GetAttribute("name") ?? node.GetAttribute("text"),
        AutomationId = node.GetAttribute("aid") ?? node.GetAttribute("attr.id"),
        ClassName = node.GetAttribute("class") ?? node.GetAttribute("attr.class"),
        Pid = 77,
        Process = node.GetAttribute("process"),
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    }, node.NativeWindow, IsSensitive: node.GetAttribute("protected") is not null);
}

/// <summary>A releasable reference to a fake node; logs "<c>role name #n</c>" on release.</summary>
internal sealed class ReleasableFakeHandle(FakeNode node, ConcurrentQueue<string> log) : IReleasableHandle
{
    private static int s_next;

    public FakeNode Node { get; } = node;

    public int Number { get; } = Interlocked.Increment(ref s_next);

    public void Release() => log.Enqueue($"{Node.Role} {Node.GetAttribute("name")} #{Number}");
}

/// <summary>Window facts for the router from a table (handle → parent, process, class).</summary>
internal sealed class FakeWindowProbe : IWindowProbe
{
    public Dictionary<long, (long Parent, int ProcessId, string ClassName)> Windows { get; } = [];

    /// <summary>The deepest window at a point; default none.</summary>
    public Func<int, int, long> At { get; set; } = (_, _) => 0;

    public long WindowAt(int x, int y) => At(x, y);

    public IReadOnlyList<long> WindowAndAncestors(long handle)
    {
        var result = new List<long>();
        for (var current = handle; Windows.ContainsKey(current); current = Windows[current].Parent)
        {
            result.Add(current);
        }

        return result;
    }

    public WindowInfo? Describe(long handle) =>
        Windows.TryGetValue(handle, out var w) ? new WindowInfo(handle, w.ProcessId, w.ClassName) : null;
}

/// <summary>Collects log lines (e.g. to check that a failing driver is reported once).</summary>
internal sealed class ListLog : IDaemonLog
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public void Info(string message) => Lines.Enqueue("info: " + message);

    public void Warn(string message) => Lines.Enqueue("warn: " + message);

    public void Error(string message) => Lines.Enqueue("error: " + message);
}

/// <summary>A clock tests move forward by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
