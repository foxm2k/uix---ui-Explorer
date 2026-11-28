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

/// <summary>Finds the element under a screen point (real implementation: UIA driver + element registry).</summary>
public interface IElementLocator
{
    /// <returns><c>null</c> if there is no (non-excluded) element at that point.</returns>
    Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken);
}

/// <param name="IdentityKey">Stable per element; used to detect "hovered element changed".</param>
public sealed record LocatedNode(NodeSummary Node, string IdentityKey);

/// <summary>The client that started the picker and receives its notifications.</summary>
public interface IPickerClient
{
    int Id { get; }

    Task NotifyHoverAsync(NodeSummary node);

    Task NotifyPickedAsync(NodeSummary node);

    Task NotifyCancelledAsync(PickerCancelReason reason);
}

public sealed class PickerBusyException(string message) : Exception(message);
