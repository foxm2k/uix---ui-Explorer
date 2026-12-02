using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Uix.Tests.Shared;

/// <summary>
/// Minimal HTTP/1.1 server for the Web TestApp (<c>tests/TestApps/Web</c>, S15) on loopback only: IPv4 and IPv6 on the same port,
/// so <c>http://localhost:P</c> and <c>http://127.0.0.1:P</c> are two sites (a cross-site iframe becomes an out-of-process
/// iframe). <c>{{OTHER_ORIGIN}}</c> in a page becomes the other origin; <c>?freeze=ms</c> appends a script that blocks the
/// renderer for that long, shortly after load (AK-C3 "hung renderer"). Never binds a non-loopback address (no firewall prompt).
/// </summary>
internal sealed class WebTestServer : IDisposable
{
    private readonly System.Net.Sockets.TcpListener _v4;
    private readonly System.Net.Sockets.TcpListener? _v6;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _root;

    public WebTestServer(string? root = null)
    {
        _root = root ?? Path.Combine(RepoPaths.Root, "tests", "TestApps", "Web");
        for (var attempt = 0; ; attempt++)
        {
            var v4 = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            v4.Start();
            var port = ((IPEndPoint)v4.LocalEndpoint).Port;
            try
            {
                var v6 = new System.Net.Sockets.TcpListener(IPAddress.IPv6Loopback, port);
                v6.Start();
                (_v4, _v6, Port) = (v4, v6, port);
                break;
            }
            catch (SocketException) when (attempt < 10)
            {
                v4.Stop();
            }
        }

        _ = AcceptLoopAsync(_v4);
        _ = AcceptLoopAsync(_v6);
    }

    public int Port { get; }

    /// <summary>Main origin (<c>localhost</c>).</summary>
    public string Origin => $"http://localhost:{Port}";

    /// <summary>The second site (<c>127.0.0.1</c>).</summary>
    public string OtherOrigin => $"http://127.0.0.1:{Port}";

    /// <summary>A third site (<c>[::1]</c>), e.g. for a page that must not share a renderer with the others.</summary>
    public string ThirdOrigin => $"http://[::1]:{Port}";

    public string Url(string path) => Origin + "/" + path.TrimStart('/');

    public void Dispose()
    {
        _stop.Cancel();
        _v4.Stop();
        _v6?.Stop();
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(System.Net.Sockets.TcpListener? listener)
    {
        if (listener is null)
        {
            return;
        }

        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync() ?? "";
                string? host = null;
                for (var line = await reader.ReadLineAsync(); !string.IsNullOrEmpty(line); line = await reader.ReadLineAsync())
                {
                    if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    {
                        host = line[5..].Trim();
                    }
                }

                var parts = requestLine.Split(' ');
                var target = parts.Length > 1 ? parts[1] : "/";
                var (status, type, body) = Respond(target, host ?? "");
                var header = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                await stream.WriteAsync(body);
            }
            catch (Exception)
            {
                // client went away
            }
        }
    }

    private (string Status, string Type, byte[] Body) Respond(string target, string host)
    {
        var question = target.IndexOf('?', StringComparison.Ordinal);
        var path = Uri.UnescapeDataString(question < 0 ? target : target[..question]).TrimStart('/');
        var query = question < 0 ? "" : target[(question + 1)..];
        if (path.Length == 0)
        {
            path = "index.html";
        }

        var file = Path.GetFullPath(Path.Combine(_root, path));
        if (!file.StartsWith(Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            return ("404 Not Found", "text/plain", Encoding.UTF8.GetBytes("not found"));
        }

        var text = File.ReadAllText(file);
        var other = host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ? OtherOrigin : Origin;
        text = text.Replace("{{OTHER_ORIGIN}}", other, StringComparison.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith("freeze=", StringComparison.Ordinal) && int.TryParse(pair[7..], NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
            {
                text = text.Replace("</body>",
                    $"<script>setTimeout(() => {{ const end = Date.now() + {ms}; while (Date.now() < end) {{ }} }}, 300);</script></body>", StringComparison.Ordinal);
            }
        }

        return ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(text));
    }
}
