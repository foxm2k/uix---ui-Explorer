using StreamJsonRpc;
using Uix.Daemon.Picker;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Rpc;

/// <summary>JSON-RPC methods of the daemon (SPEC §6.4). One instance per client connection.</summary>
internal sealed class DaemonRpcTarget(ClientSession session, DaemonServer server)
{
    [JsonRpcMethod(UixMethods.SystemHello, UseSingleObjectParameterDeserialization = true)]
    public HelloResult Hello(HelloParams request)
    {
        if (request.ProtocolVersion != ProtocolInfo.Version)
        {
            throw new LocalRpcException(
                $"Unsupported protocol version {request.ProtocolVersion}; this daemon speaks version {ProtocolInfo.Version}.")
            {
                ErrorCode = UixErrorCodes.InvalidParams,
            };
        }

        session.ClientName = request.Client;
        server.Log.Info($"client #{session.Id} is '{request.Client}'");
        return new HelloResult
        {
            ServerVersion = server.Options.ServerVersion,
            ProtocolVersion = ProtocolInfo.Version,
            Drivers = server.Options.Drivers,
            Capabilities = server.Options.Capabilities,
        };
    }

    [JsonRpcMethod(UixMethods.SystemShutdown, UseSingleObjectParameterDeserialization = true)]
    public EmptyResult Shutdown(ShutdownParams? request = null)
    {
        server.Log.Info($"shutdown requested by client #{session.Id} ('{session.ClientName}')");
        server.RequestShutdown(afterResponse: true);
        return EmptyResult.Instance;
    }

    [JsonRpcMethod(UixMethods.PickerStart, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> PickerStartAsync(PickerStartParams? request = null)
    {
        try
        {
            await server.Picker.StartAsync(session).ConfigureAwait(false);
            return EmptyResult.Instance;
        }
        catch (PickerBusyException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.PickerBusy };
        }
    }

    [JsonRpcMethod(UixMethods.PickerCancel, UseSingleObjectParameterDeserialization = true)]
    public async Task<EmptyResult> PickerCancelAsync(PickerCancelParams? request = null)
    {
        await server.Picker.CancelAsync(PickerCancelReason.Request).ConfigureAwait(false);
        return EmptyResult.Instance;
    }
}
