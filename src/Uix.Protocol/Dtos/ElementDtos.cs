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
}

public sealed record ElementFromPointResult
{
    public required NodeSummary Node { get; init; }
}
