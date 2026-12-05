using System.Threading.Channels;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Picker;

/// <summary>Input + overlay side of the picker (real implementation: Win32 hooks and layered windows).</summary>
public interface IPickerPlatform
{
    /// <summary>Installs the input hooks for one picker session.</summary>
    Task<IPickerInput> StartInputAsync();

    Task ShowHighlightAsync(ScreenRect bounds, string label);

    Task HideHighlightAsync();
}

public interface IPickerInput
{
    ChannelReader<PickerInputEvent> Moves { get; }

    ChannelReader<PickerInputEvent> Events { get; }

    /// <summary>Removes the hooks (after pending releases were swallowed).</summary>
    Task StopAsync();
}

/// <summary>The client that started the picker and receives its notifications.</summary>
public interface IPickerClient
{
    int Id { get; }

    Task NotifyHoverAsync(NodeSummary node);

    Task NotifyPickedAsync(PickerPickedNotification notification);

    Task NotifyCancelledAsync(PickerCancelReason reason);

    Task NotifyPausedAsync(int durationMs);
}

/// <param name="reason">Short reason for the audit: <c>pickerActive</c> or (S27) <c>recorderActive</c>.</param>
public sealed class PickerBusyException(string message, string reason = "pickerActive") : Exception(message)
{
    public string Reason { get; } = reason;
}
