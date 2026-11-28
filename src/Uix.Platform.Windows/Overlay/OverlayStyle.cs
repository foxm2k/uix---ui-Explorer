namespace Uix.Platform.Windows.Overlay;

/// <param name="ColorRgb">Frame and label background as 0xRRGGBB.</param>
/// <param name="BorderThicknessDip">Frame thickness in device-independent pixels (scaled per monitor).</param>
/// <param name="LabelTextRgb">Label text colour as 0xRRGGBB.</param>
/// <param name="LabelAlpha">Label opacity (0–255).</param>
public sealed record OverlayStyle(
    uint ColorRgb = 0xFF3D00,
    int BorderThicknessDip = 3,
    uint LabelTextRgb = 0xFFFFFF,
    byte LabelAlpha = 235)
{
    public static OverlayStyle Picker { get; } = new();
}
