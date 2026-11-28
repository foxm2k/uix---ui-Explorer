using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;
using Uix.Protocol.Dtos;

namespace Uix.Protocol.Tests;

/// <summary>Talks to a <see cref="UixWire"/> endpoint with raw bytes, the way a Python client would.</summary>
public class WireFormatTests
{
    [Fact]
    public async Task Responses_are_single_LF_terminated_JSON_lines()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipeName = $"uix.test.{Guid.NewGuid():N}";
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(ct), client.ConnectAsync(ct));

        using var rpc = UixWire.CreateRpc(server);
        rpc.AddLocalRpcTarget(new EchoTarget());
        rpc.StartListening();

        var request = """{"jsonrpc":"2.0","id":7,"method":"test.echo","params":{"client":"raw","protocolVersion":1}}""" + "\n";
        await client.WriteAsync(Encoding.UTF8.GetBytes(request), ct);
        await client.FlushAsync(ct);

        var line = await ReadRawLineAsync(client, ct);
        Assert.EndsWith("\n", line);
        Assert.DoesNotContain("\r", line);
        Assert.Single(line.Split('\n', StringSplitOptions.RemoveEmptyEntries));

        using var doc = JsonDocument.Parse(line);
        Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
        var result = doc.RootElement.GetProperty("result");
        Assert.Equal("raw", result.GetProperty("serverVersion").GetString());
        Assert.Equal(1, result.GetProperty("protocolVersion").GetInt32());
    }

    private static async Task<string> ReadRawLineAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            bytes.Add(buffer[0]);
            if (buffer[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString([.. bytes]);
            }
        }
    }

    private sealed class EchoTarget
    {
        [JsonRpcMethod("test.echo", UseSingleObjectParameterDeserialization = true)]
        public HelloResult Echo(HelloParams p) => new()
        {
            ServerVersion = p.Client,
            ProtocolVersion = p.ProtocolVersion,
            Drivers = [],
            Capabilities = [],
        };
    }
}
