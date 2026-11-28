namespace Uix.Platform.Windows.Tests;

public class Win32UiThreadTests
{
    [Fact]
    public async Task InvokeAsync_runs_on_the_ui_thread_and_returns_the_result()
    {
        using var ui = await Win32UiThread.StartAsync("test-ui");
        var (name, isCurrent) = await ui.InvokeAsync(() => (Thread.CurrentThread.Name, ui.IsCurrentThread));
        Assert.Equal("test-ui", name);
        Assert.True(isCurrent);
        Assert.False(ui.IsCurrentThread);
    }

    [Fact]
    public async Task Exceptions_propagate_to_the_caller()
    {
        using var ui = await Win32UiThread.StartAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ui.InvokeAsync(() => throw new InvalidOperationException("boom")));
        Assert.Equal(3, await ui.InvokeAsync(() => 3)); // still alive
    }

    [Fact]
    public async Task Post_runs_in_order()
    {
        using var ui = await Win32UiThread.StartAsync();
        var seen = new List<int>();
        for (var i = 0; i < 100; i++)
        {
            var n = i;
            ui.Post(() => seen.Add(n));
        }

        await ui.InvokeAsync(() => { });
        Assert.Equal(Enumerable.Range(0, 100), seen);
    }

    [Fact]
    public async Task Calls_after_dispose_fail_instead_of_hanging()
    {
        var ui = await Win32UiThread.StartAsync();
        ui.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ui.InvokeAsync(() => 1));
    }
}
