using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Driver.Cdp;
using Uix.Driver.Web;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The web driver (browser extension, S28) as a foreign driver of the router (SPEC-PHASE6 §6.2): claims a Chromium window with tabs
/// of a connected browser (<c>supplement</c>, stitched after <c>java</c> and <c>cdp</c>; the router leaves it out where <c>cdp</c>
/// already stitches the window). Handles are <see cref="WebHandle"/>s (pure data, nothing to release). Summaries as CDP:
/// <c>aid</c>/<c>class</c>/<c>fw</c> = <c>attr.id</c>, <c>attr.class</c>, <c>dom</c>.
/// </summary>
public sealed class WebInspectionDriver(WebDriver driver) : IInspectionDriver
{
    public string Tech => WebDriver.TechName;

    public IDriver SelectorDriver => driver;

    public WebDriver Driver => driver;

    public DriverStatus Status => new()
    {
        Tech = Tech,
        State = !driver.Options.Enabled ? DriverState.Disabled : driver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
        Detail = driver.StatusDetail,
    };

    /// <summary>Web content only supplements UIA: the picker without a tech never asks it.</summary>
    public bool CanClaimPrimary => false;

    public Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) => Task.FromResult(Inspected(driver.Root));

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetChildrenAsync(Handle(handle), view == TreeView.Raw, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    /// <summary>
    /// The subtree from one tab snapshot of the extension (S29b, SPEC-PHASE6 §10): rules as CDP, never a value; tags are <see cref="WebNode"/>s.
    /// </summary>
    public Task<SnapshotSubtree> GetSubtreeAsync(object handle, bool includeOffscreen, CancellationToken cancellationToken) =>
        driver.GetSnapshotAsync(Handle(handle), includeOffscreen, cancellationToken);

    public async Task<IReadOnlyList<InspectedNode>> GetPathAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetPathAsync(Handle(handle), cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    public async Task<InspectedNode> DescribeAsync(object handle, CancellationToken cancellationToken) =>
        Inspected(await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false));

    public async Task<ElementPropertiesResult> GetPropertiesAsync(object handle, CancellationToken cancellationToken) => new()
    {
        Properties = (await driver.GetPropertiesAsync(Handle(handle), cancellationToken).ConfigureAwait(false))
            .Select(p => new Property { Name = p.Name, Value = p.Value, ValueType = ToValueType(p.Kind) })
            .ToArray(),
        Patterns = [],
    };

    public async Task<InspectedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken) =>
        await driver.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false) is { } node ? Inspected(node) : null;

    public InspectedNode FromSelectorNode(INode node) =>
        node is WebNode web ? Inspected(web) : throw new ArgumentException($"Not a web node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false);

    public Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) =>
        Task.FromResult(driver.Claims(window.Handle, window.ProcessId, window.ClassName) ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None);

    public async Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetEntryRootsAsync(windowHandle, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    internal static NodeSummary ToNodeSummary(WebNode node) => new()
    {
        ElementId = "",
        Tech = WebDriver.TechName,
        Role = node.Role,
        Name = node.DisplayName,
        AutomationId = node.IsEntryRoot ? null : node.GetAttribute("attr.id"),
        ClassName = node.IsEntryRoot ? null : node.GetAttribute("attr.class"),
        FrameworkId = CdpInspectionDriver.FrameworkId,
        Pid = node.Page?.ProcessId ?? 0,
        Process = node.Page?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    };

    private static InspectedNode Inspected(WebNode node) =>
        new(node.Identity, node.Handle, ToNodeSummary(node), node.NativeWindow, IsSensitive: node.Dom?.IsSensitive ?? false);

    private static WebHandle Handle(object handle) =>
        handle as WebHandle ?? throw new ArgumentException($"Not a web handle: {handle?.GetType().Name ?? "null"}.", nameof(handle));

    private static PropertyValueType ToValueType(CdpPropertyKind kind) => kind switch
    {
        CdpPropertyKind.Int => PropertyValueType.Int,
        CdpPropertyKind.Double => PropertyValueType.Double,
        CdpPropertyKind.Bool => PropertyValueType.Bool,
        CdpPropertyKind.Rect => PropertyValueType.Rect,
        _ => PropertyValueType.String,
    };
}
