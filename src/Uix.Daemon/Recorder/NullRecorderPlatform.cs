using System.Threading.Channels;
using Uix.Platform.Windows.Input;

namespace Uix.Daemon.Recorder;

/// <summary>A recorder platform without input or overlay (daemons in tests that do not record): recordings start and stay empty.</summary>
public sealed class NullRecorderPlatform : IRecorderPlatform
{
    public static NullRecorderPlatform Instance { get; } = new();

    public (int TimeMs, int Width, int Height) DoubleClick => (500, 4, 4);

    public (int Width, int Height) DragThreshold => (4, 4);

    public bool CapsLockOn => false;

    public Task<IRecorderInput> StartInputAsync() => Task.FromResult<IRecorderInput>(new Input());

    public Task ShowBadgeAsync(bool paused) => Task.CompletedTask;

    public Task HideBadgeAsync() => Task.CompletedTask;

    public int RootProcessAt(int x, int y) => 0;

    public nint RootWindowAt(int x, int y) => 0;

    public int ProcessOfWindow(nint window) => 0;

    public TranslatedKey Translate(int virtualKey, int scanCode, TranslatorModifiers modifiers, nint keyboardLayout) => TranslatedKey.None;

    private sealed class Input : IRecorderInput
    {
        private readonly Channel<RecorderInputEvent> _moves = Channel.CreateUnbounded<RecorderInputEvent>();
        private readonly Channel<RecorderInputEvent> _events = Channel.CreateUnbounded<RecorderInputEvent>();

        public ChannelReader<RecorderInputEvent> Moves => _moves.Reader;

        public ChannelReader<RecorderInputEvent> Events => _events.Reader;

        public Task StopAsync()
        {
            _moves.Writer.TryComplete();
            _events.Writer.TryComplete();
            return Task.CompletedTask;
        }
    }
}
