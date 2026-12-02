using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Uia;

/// <summary>Snapshot of the properties the daemon reports for an element.</summary>
/// <param name="LabeledBy">
/// Name of the element's UIA <c>LabeledBy</c> label (S12a). Read only on demand (one extra round trip per labelled element):
/// for searches that filter <c>labeledby</c>, element paths of the selector engine and the generator; <c>null</c> otherwise.
/// </param>
public sealed record UiaElementInfo(
    string Role,
    string? Name,
    string? AutomationId,
    string? ClassName,
    string? FrameworkId,
    int ProcessId,
    string? ProcessName,
    ScreenRect? Bounds,
    bool IsOffscreen,
    string? LabeledBy = null);

/// <summary>
/// The driver's native reference to an element: the FlaUI element plus the worker lane its calls go to (its process,
/// or the desktop lane for the root) and its window handle (0 if it has none), for the responsiveness probe.
/// Opaque outside the driver.
/// </summary>
public sealed class UiaElementHandle
{
    internal UiaElementHandle(FlaUI.Core.AutomationElements.AutomationElement element, WorkerLane lane, nint windowHandle)
    {
        Element = element;
        Lane = lane;
        WindowHandle = windowHandle;
    }

    internal FlaUI.Core.AutomationElements.AutomationElement Element { get; }

    public WorkerLane Lane { get; }

    /// <summary>The element's own <c>NativeWindowHandle</c> (0 if it has none); S14: attach point of foreign drivers.</summary>
    public nint WindowHandle { get; }
}

/// <param name="Elements">Hits in document order.</param>
/// <param name="Containers">Per hit: index of the nearest hit that contains it, -1 = none.</param>
public sealed record UiaFoundTree(IReadOnlyList<LocatedElement> Elements, IReadOnlyList<int> Containers);

/// <summary>A top-level window for a desktop-wide search: its element, or why it was skipped.</summary>
/// <param name="Skipped">Human-readable reason (e.g. "window (app.exe[42]) did not respond"); <c>null</c> = <paramref name="Element"/> is set.</param>
public sealed record UiaTopLevelWindow(LocatedElement? Element, string? Skipped)
{
    internal static UiaTopLevelWindow Unresponsive(Uix.Platform.Windows.TopLevelWindow window) =>
        new(null, $"window ({Uix.Platform.Windows.ProcessImage.TryGetImageName(window.ProcessId) ?? "?"}[{window.ProcessId}]) did not respond");
}

/// <summary>An element found by the driver.</summary>
/// <param name="IdentityKey">Stable for the element's lifetime (derived from the UIA RuntimeId).</param>
/// <param name="NativeElement">The driver's <see cref="UiaElementHandle"/>; only pass it back to the driver.</param>
public sealed record LocatedElement(UiaElementInfo Info, string IdentityKey, object NativeElement);

/// <summary>Kind of a property value before it was formatted for display.</summary>
public enum UiaValueKind
{
    String,
    Bool,
    Int,
    Double,
    Rect,
    Enum,
    Other,
}

/// <param name="Value">Display string; <c>null</c> for empty values.</param>
public sealed record UiaProperty(string Name, string? Value, UiaValueKind Kind);

/// <summary>All supported properties and patterns of one element (SPEC F4).</summary>
public sealed record UiaElementProperties(IReadOnlyList<UiaProperty> Properties, IReadOnlyList<string> Patterns);
