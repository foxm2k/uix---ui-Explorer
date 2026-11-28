using StreamJsonRpc;
using Uix.Driver.Uia;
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

    [JsonRpcMethod(UixMethods.TreeRoots, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeRootsResult> TreeRootsAsync(TreeRootsParams? request = null, CancellationToken cancellationToken = default) =>
        GuardAsync(UixMethods.TreeRoots, async () => new TreeRootsResult
        {
            Nodes = await server.Elements.GetRootsAsync(request?.View ?? TreeView.Control, cancellationToken).ConfigureAwait(false),
        });

    [JsonRpcMethod(UixMethods.TreeChildren, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeChildrenResult> TreeChildrenAsync(TreeChildrenParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        var offset = request.Offset ?? 0;
        var limit = request.Limit ?? ProtocolLimits.DefaultChildrenLimit;
        if (offset < 0)
        {
            throw InvalidParams("offset must be >= 0.");
        }

        if (limit is < 1 or > ProtocolLimits.MaxChildrenLimit)
        {
            throw InvalidParams($"limit must be between 1 and {ProtocolLimits.MaxChildrenLimit}.");
        }

        return GuardAsync(UixMethods.TreeChildren, async () =>
        {
            var page = await server.Elements.GetChildrenAsync(request.ElementId, request.View ?? TreeView.Control, offset, limit, cancellationToken)
                .ConfigureAwait(false);
            return new TreeChildrenResult { Nodes = page.Nodes, Total = page.Total };
        });
    }

    [JsonRpcMethod(UixMethods.TreeAncestors, UseSingleObjectParameterDeserialization = true)]
    public Task<TreeAncestorsResult> TreeAncestorsAsync(TreeAncestorsParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        return GuardAsync(UixMethods.TreeAncestors, async () => new TreeAncestorsResult
        {
            Nodes = await server.Elements.GetPathAsync(request.ElementId, request.View ?? TreeView.Control, cancellationToken).ConfigureAwait(false),
        });
    }

    [JsonRpcMethod(UixMethods.ElementProperties, UseSingleObjectParameterDeserialization = true)]
    public Task<ElementPropertiesResult> ElementPropertiesAsync(ElementPropertiesParams request, CancellationToken cancellationToken = default)
    {
        RequireElementId(request.ElementId);
        return GuardAsync(UixMethods.ElementProperties, () => server.Elements.GetPropertiesAsync(request.ElementId, cancellationToken));
    }

    [JsonRpcMethod(UixMethods.ElementFromPoint, UseSingleObjectParameterDeserialization = true)]
    public Task<ElementFromPointResult> ElementFromPointAsync(ElementFromPointParams request, CancellationToken cancellationToken = default) =>
        GuardAsync(UixMethods.ElementFromPoint, async () =>
        {
            var located = await server.Elements.FromPointAsync(request.X, request.Y, cancellationToken).ConfigureAwait(false)
                ?? throw new LocalRpcException($"No element at {request.X},{request.Y}.") { ErrorCode = UixErrorCodes.NotFound };
            return new ElementFromPointResult { Node = located.Node };
        });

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

    private static void RequireElementId(string elementId)
    {
        if (!ElementRegistry.IsWellFormed(elementId))
        {
            throw InvalidParams($"elementId '{elementId}' is malformed; expected an id like 'e:42' from an earlier response.");
        }
    }

    private static LocalRpcException InvalidParams(string message) => new(message) { ErrorCode = UixErrorCodes.InvalidParams };

    /// <summary>Maps driver failures to protocol errors (SPEC §6.4); a target app can never crash the daemon (AK5).</summary>
    private async Task<T> GuardAsync<T>(string method, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ElementStaleException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.ElementStale };
        }
        catch (ElementAccessDeniedException ex)
        {
            throw new LocalRpcException(ex.Message) { ErrorCode = UixErrorCodes.AccessDenied };
        }
        catch (TimeoutException ex)
        {
            server.Log.Warn($"{method} (client #{session.Id}) timed out: {ex.Message}");
            throw new LocalRpcException(ex.Message + " The target application may be hung.") { ErrorCode = UixErrorCodes.Timeout };
        }
        catch (Exception ex) when (ex is not (LocalRpcException or OperationCanceledException))
        {
            server.Log.Error($"{method} (client #{session.Id}) failed: {ex}");
            throw;
        }
    }
}
