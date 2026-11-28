using StreamJsonRpc;

namespace Uix.Protocol;

/// <summary>
/// Wire configuration shared by every endpoint: JSON-RPC 2.0 as NDJSON (LF-terminated, UTF-8)
/// using System.Text.Json with <see cref="UixJson"/> options (CLAUDE.md invariant 9).
/// </summary>
public static class UixWire
{
    /// <summary>Creates a message handler for a duplex stream (named pipe, in-memory pipe, …).</summary>
    public static NewLineDelimitedMessageHandler CreateHandler(Stream duplexStream)
    {
        ArgumentNullException.ThrowIfNull(duplexStream);
        var formatter = new SystemTextJsonFormatter
        {
            // The formatter adds its own converters, so it gets a private mutable copy.
            JsonSerializerOptions = UixJson.CreateOptions(),
        };
        return new NewLineDelimitedMessageHandler(duplexStream, duplexStream, formatter)
        {
            NewLine = NewLineDelimitedMessageHandler.NewLineStyle.Lf,
        };
    }

    /// <summary>Creates a (not yet listening) <see cref="JsonRpc"/> over the stream.</summary>
    public static JsonRpc CreateRpc(Stream duplexStream) => new(CreateHandler(duplexStream));
}
