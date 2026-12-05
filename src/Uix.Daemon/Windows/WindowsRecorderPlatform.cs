using Uix.Daemon.Recorder;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Platform.Windows.Overlay;

namespace Uix.Daemon.Windows;

/// <summary>
/// Real recorder platform (S27): pass-through low-level hooks and the <c>● REC</c> badge on the Win32 UI thread, the user's
/// double-click/drag settings and <c>ToUnicodeEx</c> with flag 0x4. The badge overlay is created on the first recording (no cost
/// at daemon start).
/// </summary>
/// <param name="acceptTestMarker">Only for in-process tests: let simulated input with <see cref="RecorderInputHooks.TestMarker"/> through.</param>
public sealed class WindowsRecorderPlatform(Win32UiThread ui, bool acceptTestMarker = false) : IRecorderPlatform, IAsyncDisposable
{
    public const string RecordingBadge = "\u25CF REC";
    public const string PausedBadge = "\u275A\u275A REC paused";
    private const uint RecordingRgb = 0xD32F2F;
    private const uint PausedRgb = 0x616161;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private HighlightOverlay? _badge;

    public (int TimeMs, int Width, int Height) DoubleClick => InputMetrics.DoubleClick;

    public (int Width, int Height) DragThreshold => InputMetrics.DragThreshold;

    public bool CapsLockOn => KeyTranslator.CapsLockOn();

    /// <summary>Test hook: the badge overlay (null until the first recording).</summary>
    internal HighlightOverlay? Badge => _badge;

    public async Task<IRecorderInput> StartInputAsync() => new HooksInput(await RecorderInputHooks.InstallAsync(ui, acceptTestMarker).ConfigureAwait(false));

    public async Task ShowBadgeAsync(bool paused)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _badge ??= await HighlightOverlay.CreateAsync(ui, new OverlayStyle(RecordingRgb)).ConfigureAwait(false);
            await _badge.ShowBadgeAsync(paused ? PausedBadge : RecordingBadge, paused ? PausedRgb : RecordingRgb).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task HideBadgeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_badge is not null)
            {
                await _badge.HideAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public int RootProcessAt(int x, int y) => WindowProbe.ProcessIdsAt(x, y).Root;

    public nint RootWindowAt(int x, int y) => WindowProbe.OwnersAt(x, y).RootWindow;

    public int ProcessOfWindow(nint window) => window == 0 ? 0 : WindowProbe.ProcessIdOf(window);

    public TranslatedKey Translate(int virtualKey, int scanCode, TranslatorModifiers modifiers, nint keyboardLayout) =>
        KeyTranslator.Translate(virtualKey, scanCode, modifiers, keyboardLayout);

    public async ValueTask DisposeAsync()
    {
        if (_badge is not null)
        {
            await _badge.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    private sealed class HooksInput(RecorderInputHooks hooks) : IRecorderInput
    {
        public System.Threading.Channels.ChannelReader<RecorderInputEvent> Moves => hooks.Moves;

        public System.Threading.Channels.ChannelReader<RecorderInputEvent> Events => hooks.Events;

        public Task StopAsync() => hooks.StopAsync();
    }
}
