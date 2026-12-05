using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Daemon;
using Uix.Daemon.Highlight;
using Uix.Daemon.Tests.Fakes;
using Uix.Platform.Windows.Overlay;

namespace Uix.Python.Tests;

/// <summary>
/// A real daemon RPC host (pipe, StreamJsonRpc, all services) on a fake platform and tree, with two hooks for the Python
/// tests (<c>python/tests/test_fake_daemon.py</c>): <c>tree.ancestors</c> of <see cref="HungElementId"/> hangs until it is
/// cancelled (counted in <see cref="CancelledHangs"/>), and <c>highlight.show</c> with the label <c>test:children=N</c>
/// sets the number of fake buttons (the only way a Python test can change the fake tree while it waits).
/// </summary>
internal sealed class PythonTestDaemon : IAsyncDisposable
{
    public const string HungElementId = "e:104";
    private const string ChildrenLabel = "test:children=";

    private readonly Task _run;
    private readonly StringWriter _log = new();
    private int _cancelledHangs;

    public PythonTestDaemon()
    {
        PipeName = $"uix.test.python.{Guid.NewGuid():N}";
        Elements.BeforePath = async (elementId, ct) =>
        {
            if (elementId != HungElementId)
            {
                return;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelledHangs);
                throw;
            }
        };
        Server = new DaemonServer(
            new DaemonServerOptions(PipeName, "9.9.9-test",
                ["picker", "tree", "properties", "selectors", "highlight", "generator", "screenshot", "fuzzy", "spatial", "snapshot", "recorder"]),
            Platform, Elements, new TextWriterLog(TextWriter.Synchronized(_log)), new ControlChannel(this), Screen);
        _run = Server.RunAsync(CancellationToken.None);
    }

    public string PipeName { get; }

    public string LogText => _log.ToString();

    /// <summary>Hung <c>tree.ancestors</c> calls that ended by cancellation (<c>$/cancelRequest</c> or a closed client).</summary>
    public int CancelledHangs => Volatile.Read(ref _cancelledHangs);

    public FakePickerPlatform Platform { get; } = new();

    public FakeElementService Elements { get; } = new();

    /// <summary>The fake app's process (4242) owns every point: annotated screenshots mark all buttons.</summary>
    public FakeScreenCapturePlatform Screen { get; } = new() { ProcessAt = _ => 4242 };

    public DaemonServer Server { get; }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await _run;
    }

    private sealed class ControlChannel(PythonTestDaemon owner) : IHighlightPlatform
    {
        public Task ShowAsync(IReadOnlyList<HighlightBox> boxes, uint colorRgb)
        {
            foreach (var box in boxes)
            {
                if (box.Label is { } label && label.StartsWith(ChildrenLabel, StringComparison.Ordinal))
                {
                    owner.Elements.ChildCount = int.Parse(label[ChildrenLabel.Length..], System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            return Task.CompletedTask;
        }

        public Task HideAsync() => Task.CompletedTask;
    }
}

/// <summary>
/// A "daemon" on a real pipe that never answers anything except (optionally) <c>system.hello</c>; it records every method
/// it receives, including <c>$/cancelRequest</c>.
/// </summary>
internal sealed class MuteDaemon : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;
    private readonly bool _answerHello;

    public MuteDaemon(bool answerHello)
    {
        _answerHello = answerHello;
        _accept = Task.Run(AcceptAsync);
    }

    public string PipeName { get; } = $"uix.test.python-mute.{Guid.NewGuid():N}";

    public ConcurrentQueue<string> Received { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _accept.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AcceptAsync()
    {
        var connections = new List<Task>();
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                connections.Add(Task.Run(() => ServeAsync(pipe)));
            }
        }
        catch (OperationCanceledException)
        {
        }

        await Task.WhenAll(connections);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            try
            {
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    using var message = JsonDocument.Parse(line);
                    var method = message.RootElement.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
                    Received.Enqueue(method);
                    if (method == "system.hello" && _answerHello)
                    {
                        var id = message.RootElement.GetProperty("id").GetRawText();
                        var response = "{\"jsonrpc\":\"2.0\",\"id\":" + id +
                                       ",\"result\":{\"serverVersion\":\"mute\",\"protocolVersion\":1,\"drivers\":[],\"capabilities\":[]}}\n";
                        await pipe.WriteAsync(Encoding.UTF8.GetBytes(response), _stop.Token);
                        await pipe.FlushAsync(_stop.Token);
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }
    }
}
