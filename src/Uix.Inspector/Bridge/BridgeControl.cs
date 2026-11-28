using System.Text.Json;

namespace Uix.Inspector.Bridge;

/// <summary>
/// Control messages between page and shell over <c>postMessage</c> (JSON objects; JSON-RPC lines travel as plain strings
/// and are never parsed by the shell). Page → shell: <c>connect { session, autoStart }</c>, <c>disconnect { session }</c>,
/// <c>activate { session }</c> (bring the window to the front, e.g. after a pick).
/// Shell → page: <c>connected { session, daemonStarted, hostProcessIds }</c>, <c>connectFailed { session, message }</c>,
/// <c>disconnected { session, reason }</c>. Counterpart: <c>src/inspector-web/src/rpc/webViewTransport.ts</c>.
/// </summary>
internal static class BridgeControl
{
    public const string Connect = "connect";
    public const string Disconnect = "disconnect";
    public const string Activate = "activate";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>A control message from the page; <c>null</c> if <paramref name="json"/> is not one.</summary>
    public static PageControl? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("session", out var session) || !session.TryGetInt32(out var sessionId))
            {
                return null;
            }

            var autoStart = root.TryGetProperty("autoStart", out var flag) && flag.ValueKind == JsonValueKind.True;
            return type.GetString() switch
            {
                Connect => new PageControl(Connect, sessionId, autoStart),
                Disconnect => new PageControl(Disconnect, sessionId, false),
                Activate => new PageControl(Activate, sessionId, false),
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <param name="hostProcessIds">The shell and its WebView2 browser process: a "pick" inside them means a click into the Inspector.</param>
    public static string Connected(int session, bool daemonStarted, IReadOnlyList<int> hostProcessIds) =>
        JsonSerializer.Serialize(new { type = "connected", session, daemonStarted, hostProcessIds }, Json);

    public static string ConnectFailed(int session, string message) =>
        JsonSerializer.Serialize(new { type = "connectFailed", session, message }, Json);

    public static string Disconnected(int session, string reason) =>
        JsonSerializer.Serialize(new { type = "disconnected", session, reason }, Json);
}

/// <param name="Type"><see cref="BridgeControl.Connect"/>, <see cref="BridgeControl.Disconnect"/> or <see cref="BridgeControl.Activate"/>.</param>
internal sealed record PageControl(string Type, int Session, bool AutoStart);
