using System.Security.Cryptography;
using System.Text;

namespace Uix.Inspector.DevBridge;

/// <summary>Outcome of checking a WebSocket upgrade request against the dev bridge rules.</summary>
/// <param name="Status">HTTP status to answer with: 101 = accepted.</param>
/// <param name="Response">Complete HTTP response head (status line, headers, empty line).</param>
/// <param name="Problem">Why the request was refused (for the log); <c>null</c> when accepted.</param>
internal sealed record HandshakeResult(int Status, string Response, string? Problem, bool AutoStart)
{
    public bool Accepted => Status == 101;
}

/// <summary>
/// Server side of the RFC 6455 opening handshake for the dev bridge, with its access rules: only
/// <c>GET /?token=…</c> with <c>Host: 127.0.0.1:&lt;port&gt;</c> (no DNS rebinding), the exact <c>Origin</c> of the Vite dev
/// server (no other web page) and the per-session token (compared in constant time).
/// </summary>
internal static class WebSocketHandshake
{
    /// <summary>Largest accepted request head; browsers send well under 2 KB.</summary>
    public const int MaxRequestBytes = 8 * 1024;

    private const string AcceptGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    public static HandshakeResult Evaluate(string requestHead, int port, string allowedOrigin, string token)
    {
        var lines = requestHead.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || requestLine[2] != "HTTP/1.1")
        {
            return Refuse(400, "malformed request line");
        }

        if (requestLine[0] != "GET")
        {
            return Refuse(405, $"method {requestLine[0]}");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0)
            {
                break;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                return Refuse(400, "malformed header");
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (!headers.TryAdd(name, value))
            {
                // Repeated security-relevant headers are ambiguous; refuse rather than guess which one counts.
                if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) || name.Equals("Origin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                {
                    return Refuse(400, $"duplicate {name} header");
                }

                headers[name] = headers[name] + ", " + value;
            }
        }

        if (!headers.TryGetValue("Host", out var host) || host != $"127.0.0.1:{port}")
        {
            return Refuse(403, $"host '{host}'");
        }

        if (!headers.TryGetValue("Origin", out var origin) || !string.Equals(origin, allowedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(403, $"origin '{origin}'");
        }

        var target = requestLine[1];
        var queryStart = target.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart < 0 ? target : target[..queryStart];
        if (path != "/")
        {
            return Refuse(404, $"path '{path}'");
        }

        var query = ParseQuery(queryStart < 0 ? "" : target[(queryStart + 1)..]);
        if (!query.TryGetValue("token", out var presented) || !TokenEquals(presented, token))
        {
            return Refuse(403, "missing or wrong token");
        }

        if (!headers.TryGetValue("Upgrade", out var upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
            || !headers.TryGetValue("Connection", out var connection)
            || !connection.Split(',').Any(t => t.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse(426, "not a WebSocket upgrade");
        }

        if (!headers.TryGetValue("Sec-WebSocket-Version", out var version) || version != "13")
        {
            return Refuse(426, $"WebSocket version '{version}'");
        }

        if (!headers.TryGetValue("Sec-WebSocket-Key", out var key) || !IsValidKey(key))
        {
            return Refuse(400, "invalid Sec-WebSocket-Key");
        }

        var autoStart = query.TryGetValue("autostart", out var flag) && flag == "1";
        var response =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {ComputeAccept(key)}\r\n" +
            "\r\n";
        return new HandshakeResult(101, response, null, autoStart);
    }

    /// <summary><c>Sec-WebSocket-Accept</c> for a client key (RFC 6455 §4.2.2).</summary>
    public static string ComputeAccept(string key) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + AcceptGuid)));

    /// <summary>A fresh random token (URL-safe, 256 bit).</summary>
    public static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TokenEquals(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    private static bool IsValidKey(string key)
    {
        Span<byte> buffer = stackalloc byte[32];
        return Convert.TryFromBase64String(key, buffer, out var written) && written == 16;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]);
            var value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result.TryAdd(name, value);
        }

        return result;
    }

    private static HandshakeResult Refuse(int status, string problem)
    {
        var reason = status switch
        {
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            426 => "Upgrade Required",
            _ => "Error",
        };
        var extra = status == 426 ? "Sec-WebSocket-Version: 13\r\n" : "";
        var response = $"HTTP/1.1 {status} {reason}\r\n{extra}Connection: close\r\nContent-Length: 0\r\n\r\n";
        return new HandshakeResult(status, response, problem, false);
    }
}
