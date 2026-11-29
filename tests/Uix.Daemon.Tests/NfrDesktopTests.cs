using System.Diagnostics;
using Uix.Daemon.Picker;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Overlay;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// S8, SPEC §8: overlay update ≤ 50 ms (p95) after the mouse stops, measured with the real stack (UIA driver, element
/// registry, picker service, Win32 overlay) against the WPF TestApp. Only the hooks are replaced: the test feeds the
/// mouse positions the hooks would report (no real input).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class NfrDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();

    [Fact]
    public async Task Overlay_follows_a_new_element_within_50_ms_p95()
    {
        using var ui = await Win32UiThread.StartAsync();
        await using var overlay = await HighlightOverlay.CreateAsync(ui);
        using var driver = new UiaDriver();
        var platform = new MeasuringPlatform(overlay);
        var service = new UiaElementService(driver, new ElementRegistry());
        await using var picker = new PickerService(platform, service, NullLog.Instance);
        var owner = new FakePickerClient(1);
        await picker.StartAsync(owner);

        var targets = new[] { "ClickTargetButton", "FreezeButton", "NameTextBox", "NewsletterCheckBox" }
            .Select(aid => (Aid: aid, Bounds: _app.BoundsOf(aid)))
            .ToArray();

        // Warm-up: the first lookups create the process lane and JIT the paths.
        foreach (var (_, bounds) in targets)
        {
            await platform.MoveAndWaitAsync(bounds.Center.X, bounds.Center.Y, bounds);
        }

        var samples = new List<double>();
        for (var round = 0; round < 8; round++)
        {
            foreach (var (aid, bounds) in targets)
            {
                var elapsed = await platform.MoveAndWaitAsync(bounds.Center.X, bounds.Center.Y, bounds);
                Assert.True(elapsed is not null, $"overlay did not move to {aid}");
                samples.Add(elapsed!.Value.TotalMilliseconds);
            }
        }

        samples.Sort();
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"overlay update: median {samples[samples.Count / 2]:0.0} ms, p95 {p95:0.0} ms, max {samples[^1]:0.0} ms ({samples.Count} samples)");
        Assert.True(p95 <= 50, $"p95 {p95:0.0} ms > 50 ms");

        var (frame, _) = await overlay.GetStateAsync();
        Assert.True(frame.Visible);
    }

    public void Dispose() => _app.Dispose();

    /// <summary>Feeds moves like the hooks would and times until the real overlay shows the expected rectangle.</summary>
    private sealed class MeasuringPlatform(HighlightOverlay overlay) : IPickerPlatform
    {
        private readonly FakeInput _input = new();
        private TaskCompletionSource<ScreenRect>? _shown;

        public Task<IPickerInput> StartInputAsync() => Task.FromResult<IPickerInput>(_input);

        public async Task ShowHighlightAsync(ScreenRect bounds, string label)
        {
            await overlay.ShowAsync(bounds, label);
            _shown?.TrySetResult(bounds);
        }

        public Task HideHighlightAsync() => overlay.HideAsync();

        /// <returns>Time from the move until the overlay showed <paramref name="expected"/>, <c>null</c> on timeout.</returns>
        public async Task<TimeSpan?> MoveAndWaitAsync(int x, int y, ScreenRect expected)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(3))
            {
                _shown = new TaskCompletionSource<ScreenRect>(TaskCreationOptions.RunContinuationsAsynchronously);
                var start = sw.Elapsed;
                _input.Move(x, y);
                try
                {
                    var shown = await _shown.Task.WaitAsync(TimeSpan.FromSeconds(1));
                    if (shown == expected)
                    {
                        return sw.Elapsed - start;
                    }
                }
                catch (TimeoutException)
                {
                    // same element as before (no overlay update): move elsewhere is the caller's job
                }
            }

            return null;
        }
    }
}
