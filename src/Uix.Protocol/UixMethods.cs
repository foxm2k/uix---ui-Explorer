namespace Uix.Protocol;

/// <summary>JSON-RPC method and notification names (SPEC §6.4).</summary>
public static class UixMethods
{
    public const string SystemHello = "system.hello";
    public const string SystemShutdown = "system.shutdown";

    public const string PickerStart = "picker.start";
    public const string PickerCancel = "picker.cancel";

    // Notifications (server -> client)
    public const string PickerHover = "picker.hover";
    public const string PickerPicked = "picker.picked";
    public const string PickerCancelled = "picker.cancelled";
}
