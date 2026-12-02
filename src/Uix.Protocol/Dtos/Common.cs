using System.Text.Json.Serialization;

namespace Uix.Protocol.Dtos;

/// <summary>Rectangle in physical screen pixels.</summary>
public sealed record Rect(int X, int Y, int Width, int Height);

/// <summary>Empty result object (<c>{}</c>).</summary>
public sealed record EmptyResult
{
    public static EmptyResult Instance { get; } = new();
}

/// <summary>Compact description of a UI element (SPEC §6.3).</summary>
public sealed record NodeSummary
{
    /// <summary>Opaque handle, valid while the daemon runs and the element exists.</summary>
    public required string ElementId { get; init; }

    /// <summary>Technology/driver that owns the element, e.g. <c>uia</c>.</summary>
    public required string Tech { get; init; }

    /// <summary>Driver-defined role (UIA: lower-case control type).</summary>
    public required string Role { get; init; }

    public string? Name { get; init; }

    [JsonPropertyName("aid")]
    public string? AutomationId { get; init; }

    [JsonPropertyName("class")]
    public string? ClassName { get; init; }

    [JsonPropertyName("fw")]
    public string? FrameworkId { get; init; }

    public required int Pid { get; init; }

    /// <summary>Image name of the owning process, e.g. <c>notepad.exe</c>.</summary>
    public string? Process { get; init; }

    public Rect? Rect { get; init; }

    public required bool IsOffscreen { get; init; }

    /// <summary>Absent = unknown.</summary>
    public bool? HasChildren { get; init; }

    /// <summary>
    /// Other drivers that can inspect this element's window (SPEC-PHASE3 §3.4, only at attach points, e.g. <c>["cdp"]</c>);
    /// absent = none.
    /// </summary>
    public IReadOnlyList<string>? AlternateTechs { get; init; }
}
