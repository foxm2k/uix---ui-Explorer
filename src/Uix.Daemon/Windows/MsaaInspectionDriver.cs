using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Driver.Msaa;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The MSAA/IA2 driver as a foreign driver of the router (ARCHITECTURE §6.3, §14.5, SPEC-PHASE3 §7). It claims every window of
/// another process as <c>supplement</c> <b>without</b> stitching: UIA stays the default, MSAA content appears only on request
/// (<c>msaa::</c>, <c>element.fromPoint { tech: "msaa" }</c>, <c>picker.start { tech: "msaa" }</c>) and the window's UIA element
/// names it in <c>alternateTechs</c>. Handles are <see cref="MsaaHandle"/>s wrapped as <see cref="IReleasableHandle"/>: the registry
/// hands their COM reference back to the STA lane that owns it (CLAUDE.md invariant 15). <c>aid</c>/<c>class</c>/<c>fw</c> of a
/// <see cref="NodeSummary"/> are –, the window class and <c>msaa</c> (SPEC-PHASE3 §9).
/// </summary>
public sealed class MsaaInspectionDriver(MsaaDriver driver) : IInspectionDriver
{
    public const string FrameworkId = "msaa";

    public string Tech => MsaaDriver.TechName;

    public IDriver SelectorDriver => driver;

    public DriverStatus Status => new()
    {
        Tech = Tech,
        State = driver.Options.Enabled ? DriverState.Ready : DriverState.Disabled,
        Detail = driver.StatusDetail,
    };

    /// <summary>MSAA only supplements UIA: the picker without a tech never asks it.</summary>
    public bool CanClaimPrimary => false;

    public Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) => Task.FromResult(Inspected(driver.Root));

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetChildrenAsync(Handle(handle), cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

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
        node is MsaaNode msaa ? Inspected(msaa) : throw new ArgumentException($"Not an msaa node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false);

    /// <summary>Pure Win32 facts (no COM call): every live window of another process except the desktop.</summary>
    public Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) =>
        Task.FromResult(driver.Claims(window.Handle, window.ProcessId, window.ClassName) ? new WindowClaim(ClaimLevel.Supplement, Stitch: false) : WindowClaim.None);

    public async Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetEntryRootsAsync(windowHandle, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    internal static NodeSummary ToNodeSummary(MsaaNode node) => new()
    {
        ElementId = "",
        Tech = MsaaDriver.TechName,
        Role = node.Role,
        Name = node.IsDriverRoot ? "MSAA" : node.GetAttribute("name"),
        AutomationId = null,
        ClassName = node.Info is { WindowClass.Length: > 0 } info ? info.WindowClass : null,
        FrameworkId = FrameworkId,
        Pid = node.Info?.ProcessId ?? 0,
        Process = node.Info?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    };

    private static InspectedNode Inspected(MsaaNode node) =>
        new(node.Identity, new ReleasableMsaaHandle(node.Handle), ToNodeSummary(node), node.NativeWindow,
            IsSensitive: node.Info is { } info && (info.State & MsaaDriver.StateProtected) != 0);

    private static MsaaHandle Handle(object handle) => handle switch
    {
        ReleasableMsaaHandle releasable => releasable.Handle,
        MsaaHandle msaa => msaa,
        _ => throw new ArgumentException($"Not an msaa handle: {handle?.GetType().Name ?? "null"}.", nameof(handle)),
    };

    private static PropertyValueType ToValueType(MsaaPropertyKind kind) => kind switch
    {
        MsaaPropertyKind.Int => PropertyValueType.Int,
        MsaaPropertyKind.Bool => PropertyValueType.Bool,
        MsaaPropertyKind.Rect => PropertyValueType.Rect,
        _ => PropertyValueType.String,
    };

    /// <summary>The registry's view of an MSAA handle: value-equal like the handle, released through it (never blocks).</summary>
    internal sealed record ReleasableMsaaHandle(MsaaHandle Handle) : IReleasableHandle
    {
        public void Release() => Handle.Release();
    }
}
