using System.Threading.Channels;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Recorder;

/// <summary>Input, overlay and keyboard side of the recorder (real implementation: Win32 hooks, the overlay badge, <c>ToUnicodeEx</c>).</summary>
public interface IRecorderPlatform
{
    /// <summary>Installs the pass-through input hooks of one recording (or of a resumed one).</summary>
    Task<IRecorderInput> StartInputAsync();

    /// <summary>Shows the <c>● REC</c> badge (or its paused form).</summary>
    Task ShowBadgeAsync(bool paused);

    Task HideBadgeAsync();

    /// <summary>The process of the top-level window at a point (0 = none); checked before any hit test (blocked processes).</summary>
    int RootProcessAt(int x, int y);

    /// <summary>The top-level window at a point (0 = none): the window a click makes the input context.</summary>
    nint RootWindowAt(int x, int y);

    /// <summary>The process of a window (0 = unknown); checks the foreground window of keys against blocked processes.</summary>
    int ProcessOfWindow(nint window);

    /// <summary>Double-click time (ms) and the double-click rectangle (physical pixels) of the session.</summary>
    (int TimeMs, int Width, int Height) DoubleClick { get; }

    /// <summary>Distance a button must travel while pressed to count as a drag.</summary>
    (int Width, int Height) DragThreshold { get; }

    /// <summary>Caps Lock is on (seed of the recorder's own tracking).</summary>
    bool CapsLockOn { get; }

    /// <summary>
    /// Translates a key without touching the kernel's dead-key state (<c>ToUnicodeEx</c> flag 0x4). Only called for fields that were
    /// classified as not sensitive and have no readable value (SPEC-PHASE5 §6.2).
    /// </summary>
    TranslatedKey Translate(int virtualKey, int scanCode, TranslatorModifiers modifiers, nint keyboardLayout);
}

public interface IRecorderInput
{
    ChannelReader<RecorderInputEvent> Moves { get; }

    ChannelReader<RecorderInputEvent> Events { get; }

    /// <summary>Removes the hooks at once and completes both channels.</summary>
    Task StopAsync();
}

/// <summary>The connection that started a recording; it alone receives its notifications (SPEC-PHASE5 §6.1).</summary>
public interface IRecorderClient
{
    int Id { get; }

    Task NotifyStepAsync(RecordedStep step);

    Task NotifyStepUpdatedAsync(RecordedStep step);

    Task NotifyStateAsync(RecorderStateNotification state);
}

/// <summary><c>recorder.pause/resume/stop</c> without a recording of the calling connection (→ <c>InvalidParams</c>).</summary>
public sealed class RecorderNotActiveException(string message) : Exception(message);
