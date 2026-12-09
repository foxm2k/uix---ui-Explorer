using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The daemon's element service: the router (<see cref="RoutedElementService"/>) with UIA as host driver plus the given foreign
/// drivers (S14: none in production; tests add a fake). Every returned element is registered and gets an <c>elementId</c>.
/// </summary>
/// <param name="hoverTimeout">Budget for picker hit tests (short: a hung target must not freeze the picker).</param>
/// <param name="requestTimeout">Budget for RPC requests; <c>null</c> = the driver's watchdog default.</param>
public sealed class UiaElementService(
    UiaDriver driver, ElementRegistry registry, TimeSpan? hoverTimeout = null, TimeSpan? requestTimeout = null,
    IEnumerable<IInspectionDriver>? foreign = null, IWindowProbe? probe = null, IDaemonLog? log = null)
    : RoutedElementService(new UiaInspectionDriver(driver, hoverTimeout, requestTimeout), foreign ?? [], registry, probe ?? WindowsWindowProbe.Instance, log)
{
    internal static NodeSummary ToNodeSummary(string elementId, UiaElementInfo info) => UiaInspectionDriver.ToNodeSummary(elementId, info);
}

/// <summary>The UIA driver as the router's host driver (ARCHITECTURE §6.3); all calls go through the driver's worker lanes.</summary>
public sealed class UiaInspectionDriver(UiaDriver driver, TimeSpan? hoverTimeout = null, TimeSpan? requestTimeout = null) : IInspectionDriver
{
    private readonly TimeSpan _hoverTimeout = hoverTimeout ?? TimeSpan.FromSeconds(3);

    public string Tech => UiaDriver.TechName;

    public IDriver SelectorDriver { get; } = new UiaSelectorDriver(driver, requestTimeout);

    public async Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) =>
        Inspected(await driver.GetRootAsync(requestTimeout, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetChildrenAsync(handle, ToDriverView(view), requestTimeout, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    public async Task<IReadOnlyList<InspectedNode>> GetPathAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetPathAsync(handle, ToDriverView(view), requestTimeout, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    public async Task<InspectedNode> DescribeAsync(object handle, CancellationToken cancellationToken) =>
        Inspected(await driver.DescribeAsync(handle, requestTimeout, cancellationToken).ConfigureAwait(false));

    public async Task<ElementPropertiesResult> GetPropertiesAsync(object handle, CancellationToken cancellationToken)
    {
        var result = await driver.GetPropertiesAsync(handle, requestTimeout, cancellationToken).ConfigureAwait(false);
        return new ElementPropertiesResult
        {
            Properties = result.Properties
                .Select(p => new Property { Name = p.Name, Value = p.Value, ValueType = ToValueType(p.Kind) })
                .ToArray(),
            Patterns = result.Patterns,
        };
    }

    public async Task<InspectedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken) =>
        await driver.ElementFromPointAsync(x, y, _hoverTimeout, cancellationToken).ConfigureAwait(false) is { } located ? Inspected(located) : null;

    public async Task<InspectedNode?> FocusedAsync(CancellationToken cancellationToken) =>
        await driver.FocusedElementAsync(_hoverTimeout, cancellationToken).ConfigureAwait(false) is { } located ? Inspected(located) : null;

    public InspectedNode FromSelectorNode(INode node) =>
        node is UiaNode uia ? Inspected(uia.Element) : throw new ArgumentException($"Not a UIA node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        new UiaNode(await driver.DescribeAsync(handle, requestTimeout, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Cached UIA reads of the subtree (SPEC-PHASE5 §5.3): with <paramref name="includeOffscreen"/> one call for everything, otherwise a
    /// walk that leaves offscreen elements out with their subtree (the compaction drops them anyway); tags are <see cref="UiaNode"/>s.
    /// </summary>
    public Task<SnapshotSubtree> GetSubtreeAsync(object handle, bool includeOffscreen, CancellationToken cancellationToken) =>
        driver.GetSnapshotAsync(handle, includeOffscreen, requestTimeout, cancellationToken);

    public async Task<InspectedNode?> FromNativeWindowAsync(long windowHandle, CancellationToken cancellationToken) =>
        await driver.ElementFromHandleAsync((nint)windowHandle, requestTimeout, cancellationToken).ConfigureAwait(false) is { } located ? Inspected(located) : null;

    /// <summary>UIA3 events where the provider raises them (SPEC-PHASE5 §3.2); grouped by top-level window.</summary>
    public async Task<WatchTarget> WatchAsync(object handle, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        var watch = await driver.WatchAsync(handle, onEvent, events, requestTimeout, cancellationToken).ConfigureAwait(false);
        var group = watch.TopLevelWindow != 0 ? $"uia:hwnd:{watch.TopLevelWindow:X}" : $"uia:pid:{watch.ProcessId}";
        return new WatchTarget(group, watch.Registration is { } registration ? new UiaWatchSubscription(driver, registration, watch.TopLevelWindow) : null);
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

    private static InspectedNode Inspected(LocatedElement located) => new(
        located.IdentityKey,
        located.NativeElement,
        ToNodeSummary("", located.Info),
        located.NativeElement is UiaElementHandle handle ? handle.WindowHandle : 0);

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
}

/// <summary>UIA event handlers of a watched element; disposing removes them on the element's lane (bounded by <see cref="UnwatchTimeout"/>).</summary>
internal sealed class UiaWatchSubscription(UiaDriver driver, UiaWatchRegistration registration, nint topLevelWindow) : IWatchSubscription
{
    public static readonly TimeSpan UnwatchTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Budget of the <c>WM_NULL</c> probe (like the probe before desktop-wide searches).</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(200);

    public bool IsAlive => registration.IsAlive;

    public Task<bool> IsRespondingAsync(CancellationToken cancellationToken) =>
        topLevelWindow == 0
            ? Task.FromResult(true)
            : Task.Run(() => Uix.Platform.Windows.WindowProbe.Ping(topLevelWindow, ProbeTimeout) != Uix.Platform.Windows.WindowResponse.NotResponding, cancellationToken);

    public async ValueTask DisposeAsync() => await driver.UnwatchAsync(registration, UnwatchTimeout).ConfigureAwait(false);
}
