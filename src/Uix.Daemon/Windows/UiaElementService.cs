using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>Element lookups via the UIA driver; every returned element is registered and gets an <c>elementId</c>.</summary>
/// <param name="hoverTimeout">Budget for picker hit tests (short: a hung target must not freeze the picker).</param>
/// <param name="requestTimeout">Budget for RPC requests; <c>null</c> = the driver's watchdog default.</param>
public sealed class UiaElementService(UiaDriver driver, ElementRegistry registry, TimeSpan? hoverTimeout = null, TimeSpan? requestTimeout = null)
    : IElementService
{
    private readonly TimeSpan _hoverTimeout = hoverTimeout ?? TimeSpan.FromSeconds(3);

    public DriverRegistry Drivers { get; } = new([new UiaSelectorDriver(driver, requestTimeout)], UiaDriver.TechName);

    public NodeSummary Register(INode node) =>
        node is UiaNode uia ? Register(uia.Element) : throw new ArgumentException($"Not a UIA node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ResolveNodeAsync(string elementId, CancellationToken cancellationToken)
    {
        var element = Resolve(elementId);
        return new UiaNode(await ForgetIfStale(elementId, driver.DescribeAsync(element, requestTimeout, cancellationToken)).ConfigureAwait(false));
    }

    public async Task<NodeSummary> DescribeAsync(string elementId, CancellationToken cancellationToken)
    {
        var element = Resolve(elementId);
        return Register(await ForgetIfStale(elementId, driver.DescribeAsync(element, requestTimeout, cancellationToken)).ConfigureAwait(false));
    }

    public async Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        var located = await driver.ElementFromPointAsync(x, y, _hoverTimeout, cancellationToken).ConfigureAwait(false);
        return located is null ? null : new LocatedNode(Register(located), located.IdentityKey);
    }

    public async Task<IReadOnlyList<NodeSummary>> GetRootsAsync(TreeView view, CancellationToken cancellationToken)
    {
        var root = await driver.GetRootAsync(requestTimeout, cancellationToken).ConfigureAwait(false);
        return [Register(root)];
    }

    public async Task<ChildrenPage> GetChildrenAsync(string elementId, TreeView view, int offset, int limit, CancellationToken cancellationToken)
    {
        var element = Resolve(elementId);
        var children = await ForgetIfStale(elementId,
            driver.GetChildrenAsync(element, ToDriverView(view), requestTimeout, cancellationToken)).ConfigureAwait(false);

        // All children come from one cached UIA call; only the requested page gets ids.
        var page = new List<NodeSummary>(Math.Max(0, Math.Min(limit, children.Count - offset)));
        for (var i = offset; i < children.Count && page.Count < limit; i++)
        {
            page.Add(Register(children[i]));
        }

        return new ChildrenPage(page, children.Count);
    }

    public async Task<IReadOnlyList<NodeSummary>> GetPathAsync(string elementId, TreeView view, CancellationToken cancellationToken)
    {
        var element = Resolve(elementId);
        var path = await ForgetIfStale(elementId,
            driver.GetPathAsync(element, ToDriverView(view), requestTimeout, cancellationToken)).ConfigureAwait(false);
        return path.Select(Register).ToArray();
    }

    public async Task<ElementPropertiesResult> GetPropertiesAsync(string elementId, CancellationToken cancellationToken)
    {
        var element = Resolve(elementId);
        var result = await ForgetIfStale(elementId,
            driver.GetPropertiesAsync(element, requestTimeout, cancellationToken)).ConfigureAwait(false);
        return new ElementPropertiesResult
        {
            Properties = result.Properties
                .Select(p => new Property { Name = p.Name, Value = p.Value, ValueType = ToValueType(p.Kind) })
                .ToArray(),
            Patterns = result.Patterns,
        };
    }

    internal static NodeSummary ToNodeSummary(string elementId, UiaElementInfo info) => new()
    {
        ElementId = elementId,
        Tech = UiaDriver.TechName,
        Role = info.Role,
        Name = info.Name,
        AutomationId = info.AutomationId,
        ClassName = info.ClassName,
        FrameworkId = info.FrameworkId,
        Pid = info.ProcessId,
        Process = info.ProcessName,
        Rect = info.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = info.IsOffscreen,
    };

    internal static UiaTreeView ToDriverView(TreeView view) => view switch
    {
        TreeView.Raw => UiaTreeView.Raw,
        TreeView.Content => UiaTreeView.Content,
        _ => UiaTreeView.Control,
    };

    private static PropertyValueType ToValueType(UiaValueKind kind) => kind switch
    {
        UiaValueKind.String => PropertyValueType.String,
        UiaValueKind.Bool => PropertyValueType.Bool,
        UiaValueKind.Int => PropertyValueType.Int,
        UiaValueKind.Double => PropertyValueType.Double,
        UiaValueKind.Rect => PropertyValueType.Rect,
        UiaValueKind.Enum => PropertyValueType.Enum,
        _ => PropertyValueType.Other,
    };

    private NodeSummary Register(LocatedElement located) =>
        ToNodeSummary(registry.Register(located.IdentityKey, located.NativeElement), located.Info);

    private object Resolve(string elementId) =>
        registry.TryGet(elementId, out var element) && element is not null
            ? element
            : throw new ElementStaleException(
                $"Unknown or expired elementId '{elementId}'. Ids are valid only while the element exists and the daemon runs; query the tree again.");

    /// <summary>A vanished element is removed from the registry right away, so later calls fail fast.</summary>
    private async Task<T> ForgetIfStale<T>(string elementId, Task<T> call)
    {
        try
        {
            return await call.ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            registry.Remove(elementId);
            throw;
        }
    }
}
