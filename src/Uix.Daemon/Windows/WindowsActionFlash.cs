using Uix.Core.Drivers;
using Uix.Daemon.Actions;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;

namespace Uix.Daemon.Windows;

/// <summary>
/// The action highlight (SPEC-PHASE4 §3.8): an own overlay instance (never replaces a client's highlight) shown for 500 ms with
/// <c>uix · click</c> etc. Fire-and-forget: the action never waits for it. Overlays are <c>WS_DISABLED</c>, click-through and
/// excluded from screen capture, so the flash takes no input and never covers a hit test.
/// </summary>
public sealed class WindowsActionFlash(Win32UiThread ui, IDaemonLog log) : IActionFlash, IAsyncDisposable
{
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(500);

    private static readonly OverlayStyle Style = new(ColorRgb: 0x2E7D32, BorderThicknessDip: 2);

    private readonly SemaphoreSlim _create = new(1, 1);
    private HighlightOverlay? _overlay;
    private int _version;
    private int _failures;

    public void Flash(NodeBounds bounds, string label)
    {
        var version = Interlocked.Increment(ref _version);
        _ = Task.Run(async () =>
        {
            try
            {
                var overlay = await OverlayAsync().ConfigureAwait(false);
                await overlay.ShowAsync(new ScreenRect(bounds.X, bounds.Y, bounds.Width, bounds.Height), label).ConfigureAwait(false);
                await Task.Delay(Duration).ConfigureAwait(false);
                if (Volatile.Read(ref _version) == version)
                {
                    await overlay.HideAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (Interlocked.Increment(ref _failures) == 1)
            {
                log.Warn($"action flash failed (shown once): {ex.Message}");
            }
            catch (Exception)
            {
                // reported once above
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_overlay is { } overlay)
        {
            await overlay.DisposeAsync().ConfigureAwait(false);
        }

        _create.Dispose();
    }

    private async Task<HighlightOverlay> OverlayAsync()
    {
        if (Volatile.Read(ref _overlay) is { } existing)
        {
            return existing;
        }

        await _create.WaitAsync().ConfigureAwait(false);
        try
        {
            return _overlay ??= await HighlightOverlay.CreateAsync(ui, Style).ConfigureAwait(false);
        }
        finally
        {
            _create.Release();
        }
    }
}
