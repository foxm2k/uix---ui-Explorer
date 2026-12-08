using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests.Desktop;

/// <summary>
/// The loopback test bridge of SPEC-PHASE6 §13: the test build of the extension opens a WebSocket here instead of the native port; for
/// every connection the bridge starts the real (installed) native host like the browser would – origin argument, the browser's
/// environment – and relays text messages ↔ length-prefixed frames. No registry, no fixed port; only the test extension's origin.
/// </summary>
internal sealed class TestBridge : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<Process> _hosts = [];
    private readonly string _hostExe;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly Task _accept;
    private int _connections;

    public TestBridge(string hostExe, IReadOnlyDictionary<string, string> environment)
    {
        _hostExe = hostExe;
        _environment = environment;
        _listener.Start();
        _accept = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Connections the extension opened so far (one per service-worker start).</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>Hosts that are still running.</summary>
    public int RunningHosts => _hosts.Count(h => !h.HasExited);

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var connection = client;
        var stream = client.GetStream();
        var headers = await ReadHeadersAsync(stream);
        var origin = BridgeInfo.OriginOf(BridgeInfo.TestExtensionId).TrimEnd('/');
        if (headers is null || !headers.TryGetValue("sec-websocket-key", out var key) || headers.GetValueOrDefault("origin") != origin)
        {
            await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
            return;
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
        using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        Interlocked.Increment(ref _connections);

        // Started like the browser does (SPEC-PHASE6 §4.1): origin and parent window as arguments, all three streams redirected (no
        // inherited test-host handles).
        var info = new ProcessStartInfo(_hostExe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(BridgeInfo.OriginOf(BridgeInfo.TestExtensionId));
        info.ArgumentList.Add("--parent-window=0");

        // The extension may connect before the fixture knows the browser's pid (S29a: the page loads with the browser via --app=):
        // a host without it would announce browser 0 and be turned away by the daemon.
        for (var waited = 0; waited < 300 && !_environment.ContainsKey("UIX_NATIVE_HOST_BROWSER_PID"); waited++)
        {
            await Task.Delay(100);
        }

        foreach (var (name, value) in _environment)
        {
            info.Environment[name] = value;
        }

        var host = Process.Start(info)!;
        _hosts.Add(host);
        _ = host.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var toHost = Task.Run(async () =>
        {
            var stdin = host.StandardInput.BaseStream;
            var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(chunk, _stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    buffer.Write(chunk, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        var header = new byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(header, (int)buffer.Length);
                        await stdin.WriteAsync(header, _stop.Token);
                        await stdin.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), _stop.Token);
                        await stdin.FlushAsync(_stop.Token);
                        buffer.SetLength(0);
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                // the extension or the host went away
            }
            finally
            {
                try
                {
                    host.StandardInput.Close(); // the host ends on stdin EOF, like with a closed native port
                }
                catch (IOException)
                {
                    // already gone
                }
            }
        });
        var fromHost = Task.Run(async () =>
        {
            var stdout = host.StandardOutput.BaseStream;
            var header = new byte[4];
            try
            {
                while (true)
                {
                    await stdout.ReadExactlyAsync(header, _stop.Token);
                    var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
                    await stdout.ReadExactlyAsync(body, _stop.Token);
                    await socket.SendAsync(body, WebSocketMessageType.Text, true, _stop.Token);
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException or WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                // host exited (closes the port) or the extension went away
            }

            try
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "host exited", CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
            {
                // already closed
            }
        });
        await Task.WhenAny(toHost, fromHost);
        await Task.WhenAll(toHost, fromHost).WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { }, TaskScheduler.Default);
        Kill(host);
    }

    private static async Task<Dictionary<string, string>?> ReadHeadersAsync(Stream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one) == 0)
            {
                return null;
            }

            bytes.Add(one[0]);
            if (bytes.Count >= 4 && bytes[^1] == '\n' && bytes[^2] == '\r' && bytes[^3] == '\n' && bytes[^4] == '\r')
            {
                break;
            }
        }

        var lines = Encoding.ASCII.GetString([.. bytes]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].StartsWith("GET /bridge ", StringComparison.Ordinal))
        {
            return null;
        }

        return lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim().ToLowerInvariant(), p => p[1].Trim(), StringComparer.Ordinal);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // gone
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accept.ContinueWith(_ => { }, TaskScheduler.Default);
        foreach (var host in _hosts)
        {
            Kill(host);
        }

        _stop.Dispose();
    }
}
