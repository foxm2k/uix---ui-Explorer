namespace Uix.Protocol.Dtos;

/// <summary>Type of the original property value; <see cref="Property.Value"/> is always a display string.</summary>
public enum PropertyValueType
{
    String,
    Bool,
    Int,
    Double,
    Rect,
    Enum,
    Other,
}

/// <summary>One provider property of an element (SPEC §6.3).</summary>
public sealed record Property
{
    /// <summary>Element properties by name (<c>AutomationId</c>); pattern properties prefixed (<c>Value.Value</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Display string; absent if the provider returned an empty value.</summary>
    public string? Value { get; init; }

    public required PropertyValueType ValueType { get; init; }
}

public sealed record ElementPropertiesParams
{
    public required string ElementId { get; init; }
}

public sealed record ElementPropertiesResult
{
    public required IReadOnlyList<Property> Properties { get; init; }

    /// <summary>Names of the supported control patterns, e.g. <c>Invoke</c>, <c>Value</c>.</summary>
    public required IReadOnlyList<string> Patterns { get; init; }
}

/// <summary>Physical screen coordinates.</summary>
public sealed record ElementFromPointParams
{
    public required int X { get; init; }

    public required int Y { get; init; }

    /// <summary>
    /// Only this driver's element (SPEC-PHASE3 §3.5, capability <c>multitech</c>): <c>NotFound</c> if it has none there,
    /// <c>UnsupportedTech</c> if the driver is unknown or not ready. Absent = the router decides (a <c>primary</c> claim, else UIA).
    /// </summary>
    public string? Tech { get; init; }
}

public sealed record ElementFromPointResult
{
    public required NodeSummary Node { get; init; }
}

/// <summary>
/// <c>element.screenshot</c> (S10, SPEC-PHASE2 §3): exactly one of <see cref="ElementId"/> or <see cref="Rect"/> (checked by the server).
/// </summary>
public sealed record ElementScreenshotParams
{
    /// <summary>Element to capture (its current rectangle).</summary>
    public string? ElementId { get; init; }

    /// <summary>Screen rectangle to capture, in physical pixels.</summary>
    public Rect? Rect { get; init; }

    /// <summary>Pixels added on every side before clipping to the virtual screen; default 0, 0–500.</summary>
    public int? Padding { get; init; }

    /// <summary>Longest edge of the image; larger captures are scaled down proportionally (never up). 16–8192, default: no scaling.</summary>
    public int? MaxDimension { get; init; }
}

public sealed record ElementScreenshotResult
{
    /// <summary>Always <c>image/png</c>.</summary>
    public required string MimeType { get; init; }

    /// <summary>The image, base64-encoded.</summary>
    public required string Data { get; init; }

    /// <summary>Image size in pixels (after scaling).</summary>
    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>The captured screen area in physical pixels (after padding and clipping).</summary>
    public required Rect Rect { get; init; }

    /// <summary>Image width / captured width (1 = not scaled).</summary>
    public required double Scale { get; init; }

    /// <summary>Element targets only: another window covers part of the element (the image then shows that window).</summary>
    public bool? Occluded { get; init; }
}
