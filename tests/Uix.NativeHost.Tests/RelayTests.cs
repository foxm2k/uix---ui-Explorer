using System.IO.Pipelines;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Protocol.Bridge;

namespace Uix.NativeHost.Tests;

/// <summary>
/// SPEC-PHASE6 §4.1: the relay between the browser's framing (in-memory pipes) and the daemon's NDJSON bridge pipe (a real named
/// pipe with a private name): hello injection, validation, chunk reassembly, size limits, daemon restarts, no content in the log.
/// </summary>
public class RelayTests
{
    private const string Secret = "S3CRET-relay-content";

    [Fact]
    public async Task Host_hello_comes_first_and_messages_pass_as_compact_lines()
    {
        await using var h = await RelayHarness.StartAsync();
        var hello = JsonNode.Parse(await h.DaemonLineAsync())!;
        Assert.Equal("host.hello", hello["method"]!.GetValue<string>());
        Assert.Equal(4242, hello["params"]!["browserPid"]!.GetValue<int>());
        Assert.Equal(BridgeInfo.OriginOf(BridgeInfo.TestExtensionId), hello["params"]!["origin"]!.GetValue<string>());

        await h.FromBrowserAsync("{\n  \"jsonrpc\": \"2.0\", \"method\": \"tabs.changed\", \"params\": { \"text\": \"a\\nb\" }\n}");
        var line = await h.DaemonLineAsync();
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"tabs.changed\",\"params\":{\"text\":\"a\\nb\"}}", line);

        // Page text is not inflated by HTML-safe escaping (non-ASCII, <, >, &, ' stay literal); control characters stay escaped.
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"tabs.changed\",\"params\":{\"text\":\"Grüße <a href='x'>&</a>\\t\"}}");
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"tabs.changed\",\"params\":{\"text\":\"Grüße <a href='x'>&</a>\\t\"}}", await h.DaemonLineAsync());

        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tabs.list\",\"params\":{}}");
        var frame = JsonNode.Parse(await h.BrowserFrameAsync())!;
        Assert.Equal(7, frame["id"]!.GetValue<int>());
    }

    [Fact]
    public async Task Malformed_or_too_deep_messages_are_dropped_and_never_logged()
    {
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync(); // host.hello
        await h.FromBrowserAsync($"{{\"method\":\"{Secret}\""); // not JSON
        await h.FromBrowserAsync($"[\"{Secret}\"]"); // not an object
        await h.FromBrowserAsync(string.Concat(Enumerable.Repeat("{\"a\":", 300)) + $"\"{Secret}\"" + new string('}', 300)); // too deep
        await h.FromBrowserAsync($"{{\"jsonrpc\":\"2.0\",\"method\":\"tabs.changed\",\"params\":{{\"title\":\"{Secret}\"}}}}");
        var line = await h.DaemonLineAsync();
        Assert.Contains("tabs.changed", line, StringComparison.Ordinal); // the first valid message is the next line

        await h.ToBrowserLineAsync($"not json {Secret}");
        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"daemon.hello\",\"params\":{\"bridgeVersion\":1,\"actions\":false}}");
        Assert.Contains("daemon.hello", await h.BrowserFrameAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(h.Log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
        Assert.Contains(h.Log.Lines, l => l.Contains("malformed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Chunked_results_are_reassembled_into_one_line()
    {
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync();
        var whole = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 12, result = new { text = Secret + new string('x', 5000) } });
        var parts = Enumerable.Range(0, (whole.Length + 999) / 1000).Select(i => whole.Substring(i * 1000, Math.Min(1000, whole.Length - (i * 1000)))).ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            await h.FromBrowserAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "chunk", @params = new { id = 12, seq = i, last = i == parts.Count - 1, data = parts[i] } }));
        }

        Assert.Equal(whole, await h.DaemonLineAsync());
        Assert.DoesNotContain(h.Log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Chunks_out_of_order_become_a_too_large_error_for_the_request()
    {
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync();
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"chunk\",\"params\":{\"id\":5,\"seq\":0,\"last\":false,\"data\":\"{\\\"a\\\"\"}}");
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"chunk\",\"params\":{\"id\":5,\"seq\":2,\"last\":true,\"data\":\":1}\"}}");
        var error = JsonNode.Parse(await h.DaemonLineAsync())!;
        Assert.Equal(5, error["id"]!.GetValue<int>());
        Assert.Equal(BridgeErrorCodes.TooLarge, error["error"]!["code"]!.GetValue<int>());

        // A stray continuation without a start is dropped; the relay keeps working.
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"chunk\",\"params\":{\"id\":6,\"seq\":1,\"last\":true,\"data\":\"x\"}}");
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"tabs.changed\",\"params\":{}}");
        Assert.Contains("tabs.changed", await h.DaemonLineAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_daemon_message_above_the_browser_limit_is_answered_with_an_error()
    {
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync();
        var big = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 99, method = "dom.snapshot", @params = new { pad = new string('y', BridgeInfo.MaxHostToBrowserBytes) } });
        await h.ToBrowserLineAsync(big);
        var error = JsonNode.Parse(await h.DaemonLineAsync())!;
        Assert.Equal(99, error["id"]!.GetValue<int>());
        Assert.Equal(BridgeErrorCodes.TooLarge, error["error"]!["code"]!.GetValue<int>());

        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"id\":100,\"method\":\"tabs.list\",\"params\":{}}");
        Assert.Contains("\"id\":100", await h.BrowserFrameAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_daemon_the_host_waits_and_after_a_restart_repeats_both_hellos()
    {
        await using var h = await RelayHarness.StartAsync(daemonAvailable: false);
        await h.FromBrowserAsync("{\"jsonrpc\":\"2.0\",\"method\":\"ext.hello\",\"params\":{\"bridgeVersion\":1,\"extensionVersion\":\"0.1.0\",\"profileId\":\"p1\",\"browserName\":\"chromium\",\"browserVersion\":\"153\"}}");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Contains(h.Log.Lines, l => l.Contains("never starts one", StringComparison.Ordinal));

        h.DaemonAvailable = true;
        await h.AcceptDaemonAsync();
        Assert.Contains("host.hello", await h.DaemonLineAsync(), StringComparison.Ordinal);
        Assert.Contains("\"profileId\":\"p1\"", await h.DaemonLineAsync(), StringComparison.Ordinal);

        await h.RestartDaemonAsync();
        Assert.Contains("host.hello", await h.DaemonLineAsync(), StringComparison.Ordinal);
        Assert.Contains("ext.hello", await h.DaemonLineAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lost_daemon_is_announced_to_the_extension_before_the_next_daemon_says_hello()
    {
        // S29b (popup kept saying "connected", S28 known issue): the host tells the extension with its own message.
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync(); // host.hello
        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"daemon.hello\",\"params\":{\"bridgeVersion\":1,\"actions\":true}}");
        Assert.Contains("daemon.hello", await h.BrowserFrameAsync(), StringComparison.Ordinal);

        await h.RestartDaemonAsync();
        var closed = JsonNode.Parse(await h.BrowserFrameAsync())!;
        Assert.Equal(BridgeMethods.HostDaemonClosed, closed["method"]!.GetValue<string>());
        Assert.Null(closed["id"]);
        Assert.Contains("host.hello", await h.DaemonLineAsync(), StringComparison.Ordinal);

        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"daemon.hello\",\"params\":{\"bridgeVersion\":1,\"actions\":false}}");
        Assert.Contains("\"actions\":false", await h.BrowserFrameAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_messages_from_the_daemon_are_dropped()
    {
        // S29b review: only the host may say host.daemonClosed/host.hello to the extension; the next real message still arrives.
        await using var h = await RelayHarness.StartAsync();
        await h.DaemonLineAsync(); // host.hello
        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"host.daemonClosed\",\"params\":{}}");
        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"host.hello\",\"params\":{}}");
        await h.ToBrowserLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"daemon.hello\",\"params\":{\"bridgeVersion\":1,\"actions\":false}}");
        var frame = await h.BrowserFrameAsync();
        Assert.Contains("daemon.hello", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("host.", frame, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stdin_eof_ends_with_0_and_broken_framing_with_3()
    {
        await using (var h = await RelayHarness.StartAsync())
        {
            await h.DaemonLineAsync();
            Assert.Equal(NativeHostRelay.ExitOk, await h.CloseStdinAsync());
        }

        await using (var h = await RelayHarness.StartAsync())
        {
            await h.DaemonLineAsync();
            await h.RawStdinAsync([0, 0, 0, 0]);
            Assert.Equal(NativeHostRelay.ExitFraming, await h.ExitAsync());
        }
    }

    internal sealed class RecordingLog : IHostLog
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return _lines.ToArray();
                }
            }
        }

        public void Write(string message)
        {
            lock (_lines)
            {
                _lines.Add(message);
            }
        }
    }

    private sealed class RelayHarness : IAsyncDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
        private readonly Pipe _stdin = new();
        private readonly Pipe _stdout = new();
        private readonly string _pipeName = "uix.test.relay." + Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource _stop = new();
        private readonly Stream _stdinWriter;
        private readonly Stream _stdoutReader;
        private NamedPipeServerStream? _server;
        private StreamReader? _reader;
        private Task<int> _run = Task.FromResult(0);

        private RelayHarness()
        {
            _stdinWriter = _stdin.Writer.AsStream();
            _stdoutReader = _stdout.Reader.AsStream();
        }

        public RecordingLog Log { get; } = new();

        public volatile bool DaemonAvailable;

        public static async Task<RelayHarness> StartAsync(bool daemonAvailable = true)
        {
            var h = new RelayHarness { DaemonAvailable = daemonAvailable };
            var hello = new HostHello { HostVersion = "0.1.0", Origin = BridgeInfo.OriginOf(BridgeInfo.TestExtensionId), BrowserPid = 4242, BrowserExe = "chrome.exe", ParentWindow = 0 };
            var relay = new NativeHostRelay(hello, h.ConnectAsync, h.Log) { DiscoveryInterval = TimeSpan.FromMilliseconds(50) };
            h._run = relay.RunAsync(h._stdin.Reader.AsStream(), h._stdout.Writer.AsStream(), h._stop.Token);
            if (daemonAvailable)
            {
                await h.AcceptDaemonAsync();
            }

            return h;
        }

        public async Task AcceptDaemonAsync()
        {
            _server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            await _server.WaitForConnectionAsync(TestContext.Current.CancellationToken).WaitAsync(Wait);
            _reader = new StreamReader(_server, Encoding.UTF8, false, 1 << 16, leaveOpen: true);
        }

        public async Task RestartDaemonAsync()
        {
            _reader?.Dispose();
            await _server!.DisposeAsync();
            await AcceptDaemonAsync();
        }

        public async Task<string> DaemonLineAsync() =>
            await _reader!.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wait) ?? throw new EndOfStreamException();

        public async Task ToBrowserLineAsync(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await _server!.WriteAsync(bytes, TestContext.Current.CancellationToken);
            await _server.FlushAsync(TestContext.Current.CancellationToken);
        }

        public Task FromBrowserAsync(string json) => NativeMessaging.WriteFrameAsync(_stdinWriter, Encoding.UTF8.GetBytes(json), CancellationToken.None);

        public async Task RawStdinAsync(byte[] bytes)
        {
            await _stdinWriter.WriteAsync(bytes, TestContext.Current.CancellationToken);
            await _stdinWriter.FlushAsync(TestContext.Current.CancellationToken);
        }

        public async Task<string> BrowserFrameAsync() =>
            Encoding.UTF8.GetString(await NativeMessaging.ReadFrameAsync(_stdoutReader, BridgeInfo.MaxHostToBrowserBytes, CancellationToken.None).WaitAsync(Wait)
                ?? throw new EndOfStreamException());

        public async Task<int> CloseStdinAsync()
        {
            await _stdin.Writer.CompleteAsync();
            return await ExitAsync();
        }

        public Task<int> ExitAsync() => _run.WaitAsync(Wait);

        public async ValueTask DisposeAsync()
        {
            await _stdin.Writer.CompleteAsync();
            await _stop.CancelAsync();
            try
            {
                await _run.WaitAsync(Wait);
            }
            catch (OperationCanceledException)
            {
            }

            _reader?.Dispose();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }

            _stop.Dispose();
        }

        private async Task<Stream?> ConnectAsync(CancellationToken cancellationToken)
        {
            if (!DaemonAvailable)
            {
                return null;
            }

            var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try
            {
                await client.ConnectAsync(200, cancellationToken);
                return client;
            }
            catch (TimeoutException)
            {
                await client.DisposeAsync();
                return null;
            }
        }
    }
}
