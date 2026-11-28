using System.Collections.Concurrent;
using System.Threading.Channels;
using Uix.Daemon.Picker;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests.Fakes;

internal sealed class FakePickerPlatform : IPickerPlatform
{
    private readonly Lock _gate = new();

    public Exception? StartFailure { get; set; }

    public int StartCount { get; private set; }

    public FakeInput? Input { get; private set; }

    public ConcurrentQueue<(ScreenRect Bounds, string Label)> Shown { get; } = new();

    public bool OverlayVisible { get; private set; }

    public Task<IPickerInput> StartInputAsync()
    {
        lock (_gate)
        {
            if (StartFailure is not null)
            {
                throw StartFailure;
            }

            StartCount++;
            Input = new FakeInput();
            return Task.FromResult<IPickerInput>(Input);
        }
    }

    public Task ShowHighlightAsync(ScreenRect bounds, string label)
    {
        Shown.Enqueue((bounds, label));
        OverlayVisible = true;
        return Task.CompletedTask;
    }

    public Task HideHighlightAsync()
    {
        OverlayVisible = false;
        return Task.CompletedTask;
    }
}

internal sealed class FakeInput : IPickerInput
{
    private readonly Channel<PickerInputEvent> _moves = Channel.CreateBounded<PickerInputEvent>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<PickerInputEvent> _events = Channel.CreateUnbounded<PickerInputEvent>();

    public ChannelReader<PickerInputEvent> Moves => _moves.Reader;

    public ChannelReader<PickerInputEvent> Events => _events.Reader;

    /// <summary>"Hooks removed".</summary>
    public bool Stopped { get; private set; }

    public void Move(int x, int y) => _moves.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Move, x, y));

    public void Click(int x, int y) => _events.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Click, x, y));

    public void Escape() => _events.Writer.TryWrite(new PickerInputEvent(PickerInputKind.Cancel, 0, 0));

    public Task StopAsync()
    {
        Stopped = true;
        _moves.Writer.TryComplete();
        _events.Writer.TryComplete();
        return Task.CompletedTask;
    }
}

/// <summary>Screen = vertical strip of 100px-high elements: y 0–99 → "el0", 100–199 → "el1", …; y &lt; 0 → nothing.</summary>
internal sealed class FakeLocator : IElementLocator
{
    public Func<int, int, Task<LocatedNode?>>? Override { get; set; }

    public static NodeSummary NodeFor(int index) => new()
    {
        ElementId = $"e:{index}",
        Tech = "uia",
        Role = "button",
        Name = $"Element {index}",
        AutomationId = $"el{index}",
        Pid = 4242,
        Process = "fake.exe",
        Rect = new Rect(0, index * 100, 80, 100),
        IsOffscreen = false,
    };

    public Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        if (Override is not null)
        {
            return Override(x, y);
        }

        if (y < 0)
        {
            return Task.FromResult<LocatedNode?>(null);
        }

        var index = y / 100;
        return Task.FromResult<LocatedNode?>(new LocatedNode(NodeFor(index), $"fake:{index}"));
    }
}

internal sealed class FakePickerClient(int id) : IPickerClient
{
    public int Id { get; } = id;

    public bool FailOnHover { get; set; }

    public Channel<object> Notifications { get; } = Channel.CreateUnbounded<object>();

    public bool HasPending => Notifications.Reader.TryPeek(out _);

    public Task NotifyHoverAsync(NodeSummary node)
    {
        if (FailOnHover)
        {
            throw new IOException("pipe broken");
        }

        Notifications.Writer.TryWrite(new PickerHoverNotification { Node = node });
        return Task.CompletedTask;
    }

    public Task NotifyPickedAsync(NodeSummary node)
    {
        Notifications.Writer.TryWrite(new PickerPickedNotification { Node = node });
        return Task.CompletedTask;
    }

    public Task NotifyCancelledAsync(PickerCancelReason reason)
    {
        Notifications.Writer.TryWrite(new PickerCancelledNotification { Reason = reason });
        return Task.CompletedTask;
    }

    public async Task<T> NextAsync<T>(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        var item = await Notifications.Reader.ReadAsync(cts.Token);
        return Assert.IsType<T>(item);
    }
}
