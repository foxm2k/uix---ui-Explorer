using Uix.Platform.Windows.Overlay;

namespace Uix.Daemon.Highlight;

/// <summary>Overlay side of <c>highlight.*</c> (real implementation: <see cref="HighlightOverlayPool"/>).</summary>
public interface IHighlightPlatform
{
    /// <summary>Shows exactly these boxes, replacing whatever was shown.</summary>
    Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb);

    Task HideAsync();
}

/// <summary>
/// The daemon's single highlight (separate from the picker overlay): a new <see cref="ShowAsync"/> replaces the current
/// one, which then counts as cleared. A highlight ends after its duration or on <see cref="ClearAsync"/>; it is not tied
/// to the client connection, so a short-lived CLI call can leave it on screen for its duration. Thread-safe.
/// </summary>
public sealed class HighlightService(IHighlightPlatform platform, IDaemonLog log) : IAsyncDisposable
{
    /// <summary>Default colour (blue), distinct from the picker's orange.</summary>
    public const uint DefaultColorRgb = 0x0091FF;

    private readonly SemaphoreSlim _ops = new(1, 1);
    private Active? _current;
    private long _next;
    private bool _disposed;

    /// <summary>Id of the highlight currently shown, if any (for tests and diagnostics).</summary>
    public string? CurrentId => Volatile.Read(ref _current)?.Id;

    public async Task<string> ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var active = new Active($"h:{Interlocked.Increment(ref _next)}");
            try
            {
                await platform.ShowAsync(boxes, colorRgb).ConfigureAwait(false);
            }
            catch
            {
                // A show that failed half-way may have left boxes on screen: remove everything, nothing is current.
                if (_current is { } previous)
                {
                    previous.Dispose();
                    Volatile.Write(ref _current, null);
                }

                await TryHideAsync().ConfigureAwait(false);
                throw;
            }

            _current?.Dispose();
            Volatile.Write(ref _current, active);
            _ = ExpireAsync(active, duration);
            return active.Id;
        }
        finally
        {
            _ops.Release();
        }
    }

    /// <param name="highlightId"><c>null</c> = clear whatever is shown; otherwise only if it is still the current one.</param>
    /// <returns><c>true</c> if something was cleared.</returns>
    public async Task<bool> ClearAsync(string? highlightId)
    {
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return false;
            }

            if (_current is not { } current)
            {
                // Nothing tracked: still hide on an unconditional clear, in case a failed show left something behind.
                if (highlightId is null)
                {
                    await platform.HideAsync().ConfigureAwait(false);
                }

                return false;
            }

            if (highlightId is not null && highlightId != current.Id)
            {
                return false;
            }

            await HideCurrentAsync(current).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _ops.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _ops.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_current is { } current)
            {
                await HideCurrentAsync(current).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            log.Warn($"highlight: hiding on shutdown failed: {ex.Message}");
        }
        finally
        {
            _ops.Release();
        }
    }

    private async Task HideCurrentAsync(Active current)
    {
        current.Dispose();
        Volatile.Write(ref _current, null);
        await platform.HideAsync().ConfigureAwait(false);
    }

    private async Task TryHideAsync()
    {
        try
        {
            await platform.HideAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"highlight: cleaning up after a failed show failed: {ex.Message}");
        }
    }

    private async Task ExpireAsync(Active active, TimeSpan duration)
    {
        try
        {
            await Task.Delay(duration, active.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // replaced or cleared
        }

        try
        {
            await ClearAsync(active.Id).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Warn($"highlight: expiring {active.Id} failed: {ex.Message}");
        }
    }

    /// <summary>The shown highlight; disposing it cancels its expiry timer.</summary>
    private sealed class Active : IDisposable
    {
        private readonly CancellationTokenSource _expiry = new();
        private bool _disposed;

        public Active(string id)
        {
            Id = id;
            Token = _expiry.Token;
        }

        public string Id { get; }

        /// <summary>Captured up front: stays usable (cancelled) after <see cref="Dispose"/>.</summary>
        public CancellationToken Token { get; }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _expiry.Cancel();
            _expiry.Dispose();
        }
    }
}

/// <summary>Used when no overlay is available (tests that do not care about highlights).</summary>
public sealed class NullHighlightPlatform : IHighlightPlatform
{
    public static NullHighlightPlatform Instance { get; } = new();

    public Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb) => Task.CompletedTask;

    public Task HideAsync() => Task.CompletedTask;
}
