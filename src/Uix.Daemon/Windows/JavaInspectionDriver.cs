using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Driver.Java;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The Java Access Bridge driver as a foreign driver of the router (ARCHITECTURE §6.3, §14.6, SPEC-PHASE3 §8). It claims Java top-level
/// windows (<c>SunAwt*</c> known to the bridge) as <c>primary</c> with stitching: the picker shows Java elements without a tech, and the
/// window's UIA element gets the Java root context as an extra child. Handles are <see cref="JavaHandle"/>s wrapped as
/// <see cref="IReleasableHandle"/>: the registry's <c>Retain</c>/<c>Release</c> pin and unpin the canonical Java object, whose JNI
/// reference the driver releases on its call thread (CLAUDE.md invariant 15). <c>aid</c>/<c>class</c>/<c>fw</c> of a
/// <see cref="NodeSummary"/> are –, – and <c>java</c> (SPEC-PHASE3 §9).
/// </summary>
public sealed class JavaInspectionDriver(JavaDriver driver) : IInspectionDriver
{
    public const string FrameworkId = "java";

    private CachedStatus? _status;

    public string Tech => JavaDriver.TechName;

    public IDriver SelectorDriver => driver;

    /// <summary>Java owns its windows: hit tests and the picker without a tech ask it (SPEC-PHASE3 §3.2).</summary>
    public bool CanClaimPrimary => true;

    /// <summary>
    /// The state is live (cheap); the detail is cached for a second – the router reads the status on hot paths (claims), and the detail
    /// checks a file and process names.
    /// </summary>
    public DriverStatus Status
    {
        get
        {
            var state = !driver.Options.Enabled ? DriverState.Disabled : driver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable;
            var now = Environment.TickCount64;
            if (Volatile.Read(ref _status) is not { } cached || now - cached.At >= 1000 || cached.Status.State != state)
            {
                cached = new CachedStatus(now, new DriverStatus { Tech = Tech, State = state, Detail = driver.StatusDetail });
                Volatile.Write(ref _status, cached);
            }

            return cached.Status;
        }
    }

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
        node is JavaNode java ? Inspected(java) : throw new ArgumentException($"Not a java node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false);

    /// <summary>Java top-level windows the bridge knows: <c>primary</c> with stitching; everything else (Win32 facts only): none.</summary>
    public async Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) =>
        window.ClassName.StartsWith("SunAwt", StringComparison.Ordinal) &&
        await driver.ClaimsAsync(window.Handle, cancellationToken).ConfigureAwait(false)
            ? new WindowClaim(ClaimLevel.Primary, Stitch: true)
            : WindowClaim.None;

    public async Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetEntryRootsAsync(windowHandle, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    internal static NodeSummary ToNodeSummary(JavaNode node) => new()
    {
        ElementId = "",
        Tech = JavaDriver.TechName,
        Role = node.Role,
        Name = node.IsDriverRoot ? "Java" : node.GetAttribute("name") ?? node.GetAttribute("vname"),
        AutomationId = null,
        ClassName = null,
        FrameworkId = FrameworkId,
        Pid = node.Info?.ProcessId ?? 0,
        Process = node.Info?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    };

    private static InspectedNode Inspected(JavaNode node) =>
        new(node.Identity, new ReleasableJavaHandle(node.Handle), ToNodeSummary(node), node.NativeWindow,
            IsSensitive: JavaDriver.IsPasswordText(node.Role));

    private static JavaHandle Handle(object handle) => handle switch
    {
        ReleasableJavaHandle releasable => releasable.Handle,
        JavaHandle java => java,
        _ => throw new ArgumentException($"Not a java handle: {handle?.GetType().Name ?? "null"}.", nameof(handle)),
    };

    private static PropertyValueType ToValueType(JavaPropertyKind kind) => kind switch
    {
        JavaPropertyKind.Int => PropertyValueType.Int,
        JavaPropertyKind.Bool => PropertyValueType.Bool,
        JavaPropertyKind.Rect => PropertyValueType.Rect,
        _ => PropertyValueType.String,
    };

    private sealed record CachedStatus(long At, DriverStatus Status);

    /// <summary>The registry's view of a Java handle: value-equal like the handle, pinned while stored (never blocks).</summary>
    internal sealed record ReleasableJavaHandle(JavaHandle Handle) : IReleasableHandle
    {
        public void Retain() => Handle.Retain();

        public void Release() => Handle.Release();
    }
}
