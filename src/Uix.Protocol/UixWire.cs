using System.IO.Pipelines;
using StreamJsonRpc;

namespace Uix.Protocol;

/// <summary>
/// Wire configuration shared by every endpoint: JSON-RPC 2.0 as NDJSON (LF-terminated, UTF-8)
/// using System.Text.Json with <see cref="UixJson"/> options (CLAUDE.md invariant 9).
/// </summary>
public static class UixWire
{
    /// <summary>
    /// Creates a message handler for a duplex stream (named pipe, in-memory pipe, …). The caller keeps owning the stream
    /// and disposes it after the <see cref="JsonRpc"/>.
    /// </summary>
    /// <remarks>
    /// The writer writes straight to the stream: a completed send (e.g. the last <c>picker.cancelled</c> before a shutdown)
    /// means the bytes are in the stream, so a following <c>WaitForPipeDrain</c> really waits for the client. The stream
    /// overload of the handler copies through an internal pipe in the background instead; a close right after a send could
    /// then drop the message (S9: seen as a lost <c>picker.cancelled</c> once requests are cancelled at disconnect).
    /// </remarks>
    public static NewLineDelimitedMessageHandler CreateHandler(Stream duplexStream)
    {
        ArgumentNullException.ThrowIfNull(duplexStream);
        var formatter = new SystemTextJsonFormatter
        {
            // The formatter adds its own converters, so it gets a private mutable copy.
            JsonSerializerOptions = UixJson.CreateOptions(),
        };
        var writer = PipeWriter.Create(duplexStream, new StreamPipeWriterOptions(leaveOpen: true));
        var reader = PipeReader.Create(duplexStream, new StreamPipeReaderOptions(leaveOpen: true));
        return new NewLineDelimitedMessageHandler(writer, reader, formatter)
        {
            NewLine = NewLineDelimitedMessageHandler.NewLineStyle.Lf,
        };
    }

    /// <summary>Creates a (not yet listening) <see cref="JsonRpc"/> over the stream.</summary>
    public static JsonRpc CreateRpc(Stream duplexStream) => new(CreateHandler(duplexStream));
}
