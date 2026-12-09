using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Driver.Sap;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The SAP GUI Scripting driver (S30) as a foreign driver of the router (SPEC-PHASE6 §11.2): it claims SAP GUI session windows by window
/// class and process image only (no COM call) as <c>supplement</c> <b>without</b> stitching, so SAP content appears only on request
/// (<c>sap::</c>, <c>element.fromPoint { tech: "sap" }</c>, <c>picker.start { tech: "sap" }</c>, "Inspect with sap") and the window's UIA
/// element names <c>sap</c> in <c>alternateTechs</c> (invariant 26). Handles are <see cref="SapHandle"/>s (pure data, nothing to release).
/// <c>aid</c> = DDIC name, <c>class</c> = scripting type, <c>fw</c> = <c>sap</c> (SPEC-PHASE6 §11.4).
/// </summary>
public sealed class SapInspectionDriver(SapDriver driver) : IInspectionDriver
{
    public const string FrameworkId = "sap";

    public string Tech => SapDriver.TechName;

    public IDriver SelectorDriver => driver;

    public SapDriver Driver => driver;

    /// <summary>From registry and process list only (SPEC-PHASE6 §11.7), never from COM.</summary>
    public DriverStatus Status
    {
        get
        {
            var status = driver.Status;
            return new DriverStatus
            {
                Tech = Tech,
                State = status.Disabled ? DriverState.Disabled : status.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
                Detail = status.Detail,
            };
        }
    }

    /// <summary>SAP only supplements UIA: the picker without a tech never asks it (no COM on hover).</summary>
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
        node is SapNode sap ? Inspected(sap) : throw new ArgumentException($"Not a sap node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        await driver.DescribeAsync(Handle(handle), cancellationToken).ConfigureAwait(false);

    /// <summary>Window class and process image only (no COM call): a SAP GUI session window.</summary>
    public Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) =>
        Task.FromResult(driver.Claims(window.Handle, window.ProcessId, window.ClassName) ? new WindowClaim(ClaimLevel.Supplement, Stitch: false) : WindowClaim.None);

    public async Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetEntryRootsAsync(windowHandle, cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    /// <summary>
    /// The subtree in one call on the SAP lane (SPEC-PHASE5 §5, SPEC-PHASE6 §11.6): roles and texts as the driver reads them; fields get
    /// their text as value, a password field never. Rows that are not loaded are offscreen (and dropped unless asked for).
    /// </summary>
    public async Task<SnapshotSubtree> GetSubtreeAsync(object handle, bool includeOffscreen, CancellationToken cancellationToken)
    {
        var subtree = await driver.GetSubtreeAsync(Handle(handle), includeOffscreen, InspectionSnapshots.MaxWalkedSnapshotElements, cancellationToken)
            .ConfigureAwait(false);
        return new SnapshotSubtree(ToSnapshot(subtree.Root), subtree.Incomplete);
    }

    internal static NodeSummary ToNodeSummary(SapNode node) => new()
    {
        ElementId = "",
        Tech = SapDriver.TechName,
        Role = node.Role,
        Name = node.IsDriverRoot ? "SAP GUI" : DisplayName(node),
        AutomationId = node.GetAttribute(SapVocabulary.Name),
        ClassName = node.Info is { Type.Length: > 0 } info ? info.Type : null,
        FrameworkId = FrameworkId,
        Pid = node.Handle.ProcessId,
        Process = node.Info?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = node.IsOffscreen,
    };

    /// <summary>
    /// What a user reads as the element's name: the text of buttons, labels, tabs, windows; a field is named by its tooltip (its text is
    /// its value); a cell by its column; a row by its number. Never a password field's text.
    /// </summary>
    internal static string? DisplayName(SapNode node) => node.Handle.Kind switch
    {
        SapHandleKind.Row => $"row {node.GetAttribute(SapVocabulary.Row)}",
        SapHandleKind.Cell => node.GetAttribute(SapVocabulary.Column),
        _ when IsValueRole(node.Role) => node.GetAttribute(SapVocabulary.Tooltip) ?? node.GetAttribute(SapVocabulary.Name),
        _ => node.GetAttribute(SapVocabulary.Text) is { Length: > 0 } text ? text : node.GetAttribute(SapVocabulary.Tooltip),
    };

    /// <summary>Roles whose <c>Text</c> is the user's input (a value, not a name).</summary>
    internal static bool IsValueRole(string role) => role is "text-field" or "ctext-field" or SapVocabulary.PasswordRole or SapVocabulary.OkCodeRole or "combo-box";

    private static SnapshotElement ToSnapshot(SapSubtreeNode node)
    {
        var sap = node.Node;
        var info = sap.Info;
        var element = new SnapshotElement
        {
            Tech = SapDriver.TechName,
            Role = sap.Role,
            Name = sap.IsDriverRoot ? "SAP GUI" : DisplayName(sap),
            Value = info is { IsSensitive: false } && (IsValueRole(sap.Role) || sap.Handle.Kind == SapHandleKind.Cell) ? info.Text : null,
            Process = info?.ProcessName,
            ProcessId = sap.Handle.ProcessId,
            Bounds = sap.Bounds,
            States = (sap.IsOffscreen ? SnapshotStates.Offscreen : SnapshotStates.None)
                | (info?.IsSensitive == true ? SnapshotStates.Password : SnapshotStates.None)
                | (info is { Changeable: false } && IsValueRole(sap.Role) ? SnapshotStates.ReadOnly : SnapshotStates.None)
                | (info?.Selected == true ? SnapshotStates.Selected : SnapshotStates.None),
            IsInteractive = SapVocabulary.Vocabulary.IsInteractiveRole(sap.Role),
            Tag = sap,
        };
        foreach (var child in node.Children)
        {
            element.Children.Add(ToSnapshot(child));
        }

        return element;
    }

    private static InspectedNode Inspected(SapNode node) =>
        new(node.Identity, node.Handle, ToNodeSummary(node), node.NativeWindow, IsSensitive: node.Info?.IsSensitive ?? false);

    private static SapHandle Handle(object handle) =>
        handle as SapHandle ?? throw new ArgumentException($"Not a sap handle: {handle?.GetType().Name ?? "null"}.", nameof(handle));

    private static PropertyValueType ToValueType(SapPropertyKind kind) => kind switch
    {
        SapPropertyKind.Int => PropertyValueType.Int,
        SapPropertyKind.Bool => PropertyValueType.Bool,
        SapPropertyKind.Rect => PropertyValueType.Rect,
        _ => PropertyValueType.String,
    };
}
