using System.Text.Json;
using StreamJsonRpc;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Client;

/// <summary>
/// The daemon answered a request with a JSON-RPC error. <see cref="Code"/> is the protocol error code
/// (<see cref="Protocol.UixErrorCodes"/>), e.g. <c>ElementStale</c> or <c>Timeout</c>; <see cref="ErrorData"/> is <c>error.data</c>.
/// </summary>
/// <remarks>
/// StreamJsonRpc maps some codes of the server-error range to its own exception types (e.g. -32003 to
/// <see cref="RemoteSerializationException"/>, -32602 to <see cref="RemoteMethodNotFoundException"/>), although the
/// wire message is a plain error. <see cref="UixClient"/> normalises all of them to this exception.
/// </remarks>
public sealed class UixRpcException(int code, string message, Exception? inner = null, JsonElement? data = null) : Exception(message, inner)
{
    public int Code { get; } = code;

    /// <summary>The error's <c>data</c> object, if the daemon sent one (e.g. <see cref="ActionErrorData"/>, <see cref="SelectorSyntaxErrorData"/>).</summary>
    public JsonElement? ErrorData { get; } = data;

    /// <summary>
    /// <c>error.data</c> of <c>ActionDenied</c>, <c>NotActionable</c> and <c>ActionFailed</c> (and of <c>ActionsDisabled</c>/
    /// <c>AccessDenied</c> from an action, if present): reason, count, waited time, … (SPEC-PHASE4 §4.4).
    /// </summary>
    public ActionErrorData? ActionError
    {
        get
        {
            if (ErrorData is not { ValueKind: JsonValueKind.Object } data || !data.TryGetProperty("reason", out _))
            {
                return null;
            }

            try
            {
                return data.Deserialize<ActionErrorData>(UixJson.Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    internal static UixRpcException? From(RemoteRpcException exception)
    {
        int? code = exception switch
        {
            RemoteInvocationException invocation => invocation.ErrorCode,
            RemoteMethodNotFoundException notFound => (int)notFound.ErrorCode,
            _ => (int?)exception.ErrorCode,
        };
        return code is { } value ? new UixRpcException(value, exception.Message, exception, DataOf(exception)) : null;
    }

    private static JsonElement? DataOf(RemoteRpcException exception)
    {
        var raw = exception switch
        {
            RemoteInvocationException invocation => invocation.DeserializedErrorData ?? invocation.ErrorData,
            _ => null,
        };
        try
        {
            return raw switch
            {
                null => null,
                JsonElement element => element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : element.Clone(),
                _ => JsonSerializer.SerializeToElement(raw, raw.GetType(), UixJson.Options),
            };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
