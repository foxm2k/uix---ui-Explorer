using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Uix.Driver.Cdp.Tests.Fakes;

/// <summary>A transport whose answers the test writes by hand (<see cref="Answer"/>, <see cref="Event"/>, <see cref="Close"/>).</summary>
internal sealed class ScriptedTransport : ICdpTransport
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();

    public ConcurrentQueue<JsonObject> Sent { get; } = new();

    /// <summary>Raised for every sent request (e.g. to answer it right away).</summary>
    public Action<JsonObject>? OnSend { get; set; }

    public Task SendAsync(string message, CancellationToken cancellationToken)
    {
        var request = JsonNode.Parse(message)!.AsObject();
        Sent.Enqueue(request);
        OnSend?.Invoke(request);
        return Task.CompletedTask;
    }

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _incoming.Reader.ReadAsync(cancellationToken);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public void Answer(long id, JsonObject result, string? session = null) =>
        Write(new JsonObject { ["id"] = id, ["result"] = result, ["sessionId"] = session });

    public void Fail(long id, string message, string? session = null) =>
        Write(new JsonObject { ["id"] = id, ["error"] = new JsonObject { ["code"] = -32000, ["message"] = message }, ["sessionId"] = session });

    public void Event(string method, JsonObject parameters, string? session = null) =>
        Write(new JsonObject { ["method"] = method, ["params"] = parameters, ["sessionId"] = session });

    /// <summary>Writes a message as given (e.g. malformed JSON).</summary>
    public void Raw(string text) => _incoming.Writer.TryWrite(text);

    public void Close() => _incoming.Writer.TryComplete();

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }

    private void Write(JsonObject message)
    {
        if (message["sessionId"] is null)
        {
            message.Remove("sessionId");
        }

        _incoming.Writer.TryWrite(message.ToJsonString());
    }
}
