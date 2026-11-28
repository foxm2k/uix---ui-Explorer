using StreamJsonRpc;

namespace Uix.Client;

/// <summary>
/// The daemon answered a request with a JSON-RPC error. <see cref="Code"/> is the protocol error code
/// (<see cref="Protocol.UixErrorCodes"/>), e.g. <c>ElementStale</c> or <c>Timeout</c>.
/// </summary>
/// <remarks>
/// StreamJsonRpc maps some codes of the server-error range to its own exception types (e.g. -32003 to
/// <see cref="RemoteSerializationException"/>, -32602 to <see cref="RemoteMethodNotFoundException"/>), although the
/// wire message is a plain error. <see cref="UixClient"/> normalises all of them to this exception.
/// </remarks>
public sealed class UixRpcException(int code, string message, Exception? inner = null) : Exception(message, inner)
{
    public int Code { get; } = code;

    internal static UixRpcException? From(RemoteRpcException exception)
    {
        int? code = exception switch
        {
            RemoteInvocationException invocation => invocation.ErrorCode,
            RemoteMethodNotFoundException notFound => (int)notFound.ErrorCode,
            _ => (int?)exception.ErrorCode,
        };
        return code is { } value ? new UixRpcException(value, exception.Message, exception) : null;
    }
}
