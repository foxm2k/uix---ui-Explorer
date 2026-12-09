using System.Text;
using StreamJsonRpc.Protocol;

namespace Uix.Protocol.Tests;

/// <summary>
/// Regression: StreamJsonRpc deserializes parameters and results lazily, but its newline handler returns the read buffer to the
/// shared pool right after parsing. Under load another connection reused the buffer in between, and a valid request was rejected
/// ("'0x00' is an invalid start of a value") or could even have been read with the content of another message.
/// </summary>
public sealed class WireBufferLifetimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_keeps_its_parameters_while_later_messages_are_read()
    {
        var stream = new OneMessagePerReadStream(Enumerable.Range(0, 20).Select(Line));
        var handler = UixWire.CreateHandler(stream);
        var requests = new List<JsonRpcRequest>();
        for (var i = 0; i < 20; i++)
        {
            requests.Add(Assert.IsAssignableFrom<JsonRpcRequest>(await handler.ReadAsync(Ct)));
        }

        for (var i = 0; i < 20; i++)
        {
            Assert.True(requests[i].TryGetArgumentByNameOrIndex("selector", -1, typeof(string), out var value));
            Assert.Equal($"window-{i:00}", value);
        }
    }

    // Ids and names of equal length, so a reused buffer shows another message at the same position.
    private static string Line(int i) => "{\"jsonrpc\":\"2.0\",\"id\":" + (10 + i) + ",\"method\":\"m\",\"params\":{\"selector\":\"window-" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "\"}}\n";

    /// <summary>Like a pipe with one message per read, so every message starts in a fresh (pooled) buffer.</summary>
    private sealed class OneMessagePerReadStream(IEnumerable<string> messages) : MemoryStream
    {
        private readonly Queue<byte[]> _messages = new(messages.Select(Encoding.UTF8.GetBytes));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_messages.TryDequeue(out var message))
            {
                return ValueTask.FromResult(0);
            }

            message.CopyTo(buffer);
            return ValueTask.FromResult(message.Length);
        }
    }
}
