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

    public Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, CancellationToken cancellationToken) =>
        CaptureAsync(area, maxDimension, [], cancellationToken);

    /// <summary>Captures, scales, draws the Set-of-Mark marks into the scaled pixels (S26) and encodes.</summary>
    public async Task<CapturedImage> CaptureAsync(ScreenRect area, int? maxDimension, IReadOnlyList<SetOfMark> marks, CancellationToken cancellationToken)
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
                if (marks.Count > 0)
                {
                    SetOfMarkRenderer.Draw(pixels.Bgra, pixels.Width, pixels.Height, marks);
                }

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
        var (window, root, rootWindow) = WindowProbe.OwnersAt(point.X, point.Y);
        return new WindowOwners(window, root, rootWindow);
    }

    public long RootWindowOf(long windowHandle) => WindowProbe.RootWindowOf((nint)windowHandle);
}
