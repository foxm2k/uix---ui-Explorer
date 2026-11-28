using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>Snapshot of the properties the daemon reports for an element.</summary>
public sealed record UiaElementInfo(
    string Role,
    string? Name,
    string? AutomationId,
    string? ClassName,
    string? FrameworkId,
    int ProcessId,
    string? ProcessName,
    ScreenRect? Bounds,
    bool IsOffscreen);

/// <summary>An element found by the driver.</summary>
/// <param name="IdentityKey">Stable for the element's lifetime (derived from the UIA RuntimeId).</param>
/// <param name="NativeElement">The FlaUI element; only touch it via the driver.</param>
public sealed record LocatedElement(UiaElementInfo Info, string IdentityKey, object NativeElement);
