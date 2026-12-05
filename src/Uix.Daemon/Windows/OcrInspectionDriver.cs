using System.Globalization;
using Uix.Core.Drivers;
using Uix.Daemon.Elements;
using Uix.Driver.Ocr;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>
/// The OCR driver as a foreign driver of the router (S25, SPEC-PHASE5 §4). Strictly opt-in (invariant 22): it never claims a window
/// (no <c>alternateTechs</c> entry, no stitching) and is never asked on a hit test without <c>tech: "ocr"</c>. Handles are plain data
/// (<see cref="OcrHandle"/>, nothing to release); every inspection call re-recognises and finds the element again
/// (<see cref="OcrDriver.ResolveAsync"/>, ± 3 px), else <see cref="ElementStaleException"/>. <c>fw</c> is <c>ocr</c>, <c>pid</c>/
/// <c>process</c> those of the host.
/// </summary>
public sealed class OcrInspectionDriver(OcrDriver driver) : IInspectionDriver
{
    public string Tech => OcrDriver.TechName;

    public IDriver SelectorDriver => driver;

    public DriverStatus Status => new()
    {
        Tech = Tech,
        State = !driver.Options.Enabled ? DriverState.Disabled : driver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable,
        Detail = driver.StatusDetail,
    };

    /// <summary>OCR never claims a window: the picker without a tech never asks it (AK-O3).</summary>
    public bool CanClaimPrimary => false;

    public Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken) => Task.FromResult(Inspected(driver.Root));

    public async Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken) =>
        (await driver.GetChildrenAsync(Handle(handle), cancellationToken).ConfigureAwait(false)).Select(Inspected).ToArray();

    public async Task<IReadOnlyList<InspectedNode>> GetPathAsync(object handle, TreeView view, CancellationToken cancellationToken)
    {
        var fresh = await driver.ResolveAsync(Handle(handle), cancellationToken).ConfigureAwait(false);
        return driver.PathOf(fresh).Select(Inspected).ToArray();
    }

    public async Task<InspectedNode> DescribeAsync(object handle, CancellationToken cancellationToken) =>
        Inspected(new OcrNode(await driver.ResolveAsync(Handle(handle), cancellationToken).ConfigureAwait(false)));

    public async Task<ElementPropertiesResult> GetPropertiesAsync(object handle, CancellationToken cancellationToken)
    {
        var fresh = await driver.ResolveAsync(Handle(handle), cancellationToken).ConfigureAwait(false);
        var properties = new List<Property>
        {
            new() { Name = "Role", Value = fresh.Role, ValueType = PropertyValueType.String },
        };
        if (fresh.Text is { } text)
        {
            properties.Add(new Property { Name = "Text", Value = text, ValueType = PropertyValueType.String });
        }

        if (fresh.Bounds is { } b)
        {
            properties.Add(new Property { Name = "BoundingRectangle", Value = b.ToString(), ValueType = PropertyValueType.Rect });
        }

        if (fresh.Role == OcrVocabulary.Word && fresh.Line is { } line)
        {
            properties.Add(new Property { Name = "Line", Value = line.Text, ValueType = PropertyValueType.String });
        }

        if (fresh.Role == OcrVocabulary.Region && fresh.Host is { } host)
        {
            properties.Add(new Property { Name = "HostWindow", Value = "0x" + host.TopLevelWindow.ToString("X", CultureInfo.InvariantCulture), ValueType = PropertyValueType.String });
        }

        if (driver.LastProbe?.Language is { } language)
        {
            properties.Add(new Property { Name = "Language", Value = language, ValueType = PropertyValueType.String });
        }

        return new ElementPropertiesResult { Properties = properties, Patterns = [] };
    }

    public async Task<InspectedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken) =>
        await driver.FromPointAsync(x, y, cancellationToken).ConfigureAwait(false) is { } node ? Inspected(node) : null;

    public InspectedNode FromSelectorNode(INode node) =>
        node is OcrNode ocr ? Inspected(ocr) : throw new ArgumentException($"Not an ocr node: {node?.GetType().Name ?? "null"}.", nameof(node));

    public async Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken) =>
        new OcrNode(await driver.ResolveAsync(Handle(handle), cancellationToken).ConfigureAwait(false));

    /// <summary>OCR content changes without events: the watcher polls, grouped by the host's top-level window.</summary>
    public Task<WatchTarget> WatchAsync(object handle, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        var ocr = Handle(handle);
        return Task.FromResult(new WatchTarget(ocr.Host is { } host ? $"ocr:hwnd:{host.TopLevelWindow:X}" : "ocr", null));
    }

    internal static NodeSummary ToNodeSummary(OcrNode node) => new()
    {
        ElementId = "",
        Tech = OcrDriver.TechName,
        Role = node.Role,
        Name = node.IsDriverRoot ? "OCR" : node.Handle.Text,
        AutomationId = null,
        ClassName = null,
        FrameworkId = node.IsDriverRoot ? null : OcrVocabulary.Framework,
        Pid = node.Handle.Host?.ProcessId ?? 0,
        Process = node.Handle.Host?.ProcessName,
        Rect = node.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = false,
        HasChildren = node.Role is OcrVocabulary.Region or OcrVocabulary.Line,
    };

    private static InspectedNode Inspected(OcrNode node) => new(node.Identity, node.Handle, ToNodeSummary(node), 0, node.AttachHost);

    private static OcrHandle Handle(object handle) =>
        handle as OcrHandle ?? throw new ArgumentException($"Not an ocr handle: {handle?.GetType().Name ?? "null"}.", nameof(handle));
}

/// <summary>The host side of OCR: UIA elements (SPEC-PHASE5 §4.2). Snapshot facts without a call; refresh and window lookup on the UIA lanes.</summary>
public sealed class UiaOcrHosts(UiaDriver driver, TimeSpan? requestTimeout = null) : IOcrHostAccess
{
    public string HostTech => UiaDriver.TechName;

    public OcrHostInfo Describe(INode host)
    {
        var node = Node(host);
        var info = node.Element.Info;
        return new OcrHostInfo(node.Bounds, info.IsOffscreen, info.ProcessId, info.ProcessName, node.NativeWindow);
    }

    public async ValueTask<INode> RefreshAsync(INode host, CancellationToken cancellationToken) =>
        new UiaNode(await driver.DescribeAsync(Node(host).Element.NativeElement, requestTimeout, cancellationToken).ConfigureAwait(false));

    public async ValueTask<INode?> FromWindowAsync(long window, CancellationToken cancellationToken) =>
        await driver.ElementFromHandleAsync((nint)window, requestTimeout, cancellationToken).ConfigureAwait(false) is { } located ? new UiaNode(located) : null;

    private static UiaNode Node(INode host) =>
        host as UiaNode ?? throw new ArgumentException($"OCR hosts are UIA elements, not {host?.GetType().Name ?? "null"}.", nameof(host));
}
