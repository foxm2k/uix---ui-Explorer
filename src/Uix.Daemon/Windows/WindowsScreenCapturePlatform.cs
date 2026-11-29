using Uix.Daemon.Screenshots;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;
using Uix.Platform.Windows.Imaging;

namespace Uix.Daemon.Windows;

/// <summary>
/// Real capture platform: GDI screen capture plus the managed PNG encoder on the thread pool (never on the Win32 UI thread,
/// never a UIA call). The overlays are excluded from captures by <c>WDA_EXCLUDEFROMCAPTURE</c>. One capture at a time: a
/// maximal 8192 x 8192 capture holds about 0.5 GB (DIB plus copy) until it is encoded.
/// </summary>
public sealed class WindowsScreenCapturePlatform : IScreenCapturePlatform
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ScreenRect VirtualScreen => ScreenCapture.VirtualScreen;

    public async Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                CapturedPixels pixels;
                try
                {
                    pixels = ScreenCapture.Capture(area, maxDimension);
                }
                catch (ScreenCaptureException ex)
                {
                    throw new NotCapturableException(ex.Message);
                }

                cancellationToken.ThrowIfCancellationRequested();
                var png = PngEncoder.EncodeBgra(pixels.Bgra, pixels.Width, pixels.Height, pixels.Stride);
                return new CapturedImage(png, pixels.Width, pixels.Height);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public WindowOwners OwnersAt(ScreenPoint point)
    {
        var (window, root) = WindowProbe.ProcessIdsAt(point.X, point.Y);
        return new WindowOwners(window, root);
    }
}
