namespace Uix.Platform.Windows.Overlay;

/// <summary>One highlighted rectangle; <paramref name="Label"/> null/whitespace = frame only, no label window.</summary>
public readonly record struct HighlightBox(ScreenRect Bounds, string? Label);

/// <summary>
/// Pool of <see cref="HighlightOverlay"/>s for highlighting up to <see cref="MaxBoxes"/> elements at once.
/// Overlays are created lazily on the owning <see cref="Win32UiThread"/> and reused across shows;
/// every operation is a single hop to that thread.
/// </summary>
public sealed class HighlightOverlayPool : IAsyncDisposable
{
    public const int MaxBoxes = 50;

    private readonly Win32UiThread _ui;
    private readonly OverlayStyle _style;
    private readonly List<HighlightOverlay> _overlays = []; // only touched on the UI thread
    private volatile bool _disposed;

    private HighlightOverlayPool(Win32UiThread ui, OverlayStyle style)
    {
        _ui = ui;
        _style = style;
    }

    public static Task<HighlightOverlayPool> CreateAsync(Win32UiThread ui, OverlayStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        return Task.FromResult(new HighlightOverlayPool(ui, style ?? OverlayStyle.Picker));
    }

    /// <summary>
    /// Shows exactly these boxes (replacing whatever was shown before) in one hop to the UI thread; unused overlays are hidden.
    /// Boxes with empty bounds are skipped. <paramref name="colorRgb"/> (0xRRGGBB) colours frames and label backgrounds;
    /// label text colour and alpha come from the style.
    /// </summary>
    /// <exception cref="ArgumentException">More than <see cref="MaxBoxes"/> boxes (thrown synchronously, nothing is shown).</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed (thrown synchronously).</exception>
    public Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (boxes.Count > MaxBoxes)
        {
            throw new ArgumentException($"At most {MaxBoxes} boxes can be highlighted at once (got {boxes.Count}).", nameof(boxes));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        var snapshot = boxes.ToArray();
        return _ui.InvokeAsync(() => ShowOnUiThread(snapshot, colorRgb));
    }

    /// <exception cref="ObjectDisposedException">The pool has been disposed (thrown synchronously).</exception>
    public Task HideAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _ui.InvokeAsync(() => HideFrom(0));
    }

    /// <summary>
    /// Test hook: state of every overlay created so far. Index i is the i-th non-empty box of the last
    /// <see cref="ShowAsync"/>; entries beyond that are hidden, reusable overlays.
    /// </summary>
    internal Task<IReadOnlyList<(OverlayWindowState Frame, OverlayWindowState Label)>> GetStateAsync() =>
        _ui.InvokeAsync<IReadOnlyList<(OverlayWindowState Frame, OverlayWindowState Label)>>(
            () => _overlays.Select(o => o.ReadStateCore()).ToArray());

    /// <summary>Test hook: switches the capture exclusion of every overlay created so far (the counter-check of S10).</summary>
    internal Task SetCaptureExclusionAsync(bool exclude) =>
        _ui.InvokeAsync(() =>
        {
            foreach (var overlay in _overlays)
            {
                overlay.SetCaptureExclusionCore(exclude);
            }
        });

    /// <summary>Destroys all windows; safe to call repeatedly and after the UI thread is gone.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            await _ui.InvokeAsync(DestroyAll).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // UI thread already gone; its windows died with it.
        }
    }

    private void ShowOnUiThread(HighlightBox[] boxes, uint colorRgb)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var shown = 0;
        try
        {
            foreach (var box in boxes)
            {
                if (box.Bounds.IsEmpty)
                {
                    continue;
                }

                if (shown == _overlays.Count)
                {
                    _overlays.Add(HighlightOverlay.CreateOnUiThread(_ui, _style));
                }

                _overlays[shown].ShowCore(box.Bounds, box.Label, colorRgb);
                shown++;
            }
        }
        finally
        {
            HideFrom(shown);
        }
    }

    private void HideFrom(int start)
    {
        for (var i = start; i < _overlays.Count; i++)
        {
            _overlays[i].HideCore();
        }
    }

    private void DestroyAll()
    {
        foreach (var overlay in _overlays)
        {
            overlay.DestroyCore();
        }

        _overlays.Clear();
    }
}
