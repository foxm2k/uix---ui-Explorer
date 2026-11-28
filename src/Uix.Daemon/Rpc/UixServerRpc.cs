using System.Text.Json;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;
using Uix.Protocol;

namespace Uix.Daemon.Rpc;

/// <summary>
/// Server-side <see cref="JsonRpc"/> with protocol-conformant errors (SPEC §6.4): parameters are deserialized lazily
/// when the method is invoked, so a <see cref="JsonException"/> (missing required field, <c>null</c> for a non-nullable
/// field, unknown enum string, number as string, …) would otherwise surface as a generic invocation error (-32000).
/// </summary>
internal sealed class UixServerRpc(IJsonRpcMessageHandler handler) : JsonRpc(handler)
{
    public static UixServerRpc Create(Stream duplexStream) => new(UixWire.CreateHandler(duplexStream));

    protected override JsonRpcError.ErrorDetail CreateErrorDetails(JsonRpcRequest request, Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is JsonException json)
            {
                return new JsonRpcError.ErrorDetail
                {
                    Code = (JsonRpcErrorCode)UixErrorCodes.InvalidParams,
                    Message = $"Invalid params for '{request.Method}': {json.Message}",
                };
            }
        }

        return base.CreateErrorDetails(request, exception);
    }
}
