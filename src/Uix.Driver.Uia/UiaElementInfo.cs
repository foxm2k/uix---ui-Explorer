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
