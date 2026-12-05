using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Driver.Cdp;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The CDP driver as a foreign driver of the router (ARCHITECTURE §6.3, SPEC-PHASE3 §6): claims the outermost browser window that
/// contains a render widget (<c>supplement</c>, only with a reachable DevTools endpoint) and stitches the pages' <c>#document</c>s
/// below it. Handles are <see cref="CdpHandle"/>s (pure data, nothing to release). <c>aid</c>/<c>class</c>/<c>fw</c> of a
/// <see cref="NodeSummary"/> are <c>attr.id</c>, <c>attr.class</c> and <c>dom</c> (SPEC-PHASE3 §9).
/// </summary>
public sealed class CdpInspectionDriver(CdpDriver driver) : IInspectionDriver
{
    public const string FrameworkId = "dom";

    public string Tech => CdpDriver.TechName;

    public IDriver SelectorDriver => driver;

    private CachedStatus? _status;

    /// <summary>
    /// Cached for a second: the router reads it on hot paths (claims, registration, hit tests), and building it reads the discovery
    /// state and process names.
    /// </summary>
    public DriverStatus Status
    {
        get
        {
            var now = Environment.TickCount64;
            if (Volatile.Read(ref _status) is { } cached && now - cached.At < 1000)
            {
                return cached.Status;
            }

            var status = new DriverStatus
            {
                Tech = Tech,
                State = !driver.Options.Enabled ? DriverState.Disabled : driver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
                Detail = driver.StatusDetail,
            };
            Volatile.Write(ref _status, new CachedStatus(now, status));
            return status;
        }
    }

    private sealed record CachedStatus(long At, DriverStatus Status);

    /// <summary>CDP only supplements UIA: the picker without a tech never asks it.</summary>
    public bool CanClaimPrimary => false;

    public Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) => Task.FromResult(Inspected(driver.Root));

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetChildrenAsync(Handle(handle), view == TreeView.Raw, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    /// <summary>The subtree from the page's DOM snapshot (SPEC-PHASE5 §5.3); tags are <see cref="CdpNode"/>s.</summary>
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
        node is CdpNode cdp ? Inspected(cdp) : throw new ArgumentException($"Not a cdp node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false);

    public async Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) =>
        await driver.ClaimsAsync(window.Handle, window.ProcessId, window.ClassName, cancellationToken).ConfigureAwait(false)
            ? new WindowClaim(ClaimLevel.Supplement, Stitch: true)
            : WindowClaim.None;

    public async Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetEntryRootsAsync(windowHandle, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    internal static NodeSummary ToNodeSummary(CdpNode node) => new()
    {
        ElementId = "",
        Tech = CdpDriver.TechName,
        Role = node.Role,
        Name = node.DisplayName,
        AutomationId = node.IsEntryRoot ? null : node.GetAttribute("attr.id"),
        ClassName = node.IsEntryRoot ? null : node.GetAttribute("attr.class"),
        FrameworkId = FrameworkId,
        Pid = node.Page?.ProcessId ?? 0,
        Process = node.Page?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    };

    private static InspectedNode Inspected(CdpNode node) => new(node.Identity, node.Handle, ToNodeSummary(node), node.NativeWindow);

    private static CdpHandle Handle(object handle) =>
        handle as CdpHandle ?? throw new ArgumentException($"Not a cdp handle: {handle?.GetType().Name ?? "null"}.", nameof(handle));

    private static PropertyValueType ToValueType(CdpPropertyKind kind) => kind switch
    {
        CdpPropertyKind.Int => PropertyValueType.Int,
        CdpPropertyKind.Double => PropertyValueType.Double,
        CdpPropertyKind.Bool => PropertyValueType.Bool,
        CdpPropertyKind.Rect => PropertyValueType.Rect,
        _ => PropertyValueType.String,
    };
}
