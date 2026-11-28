using StreamJsonRpc;
using Uix.Daemon.Picker;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Rpc;

/// <summary>One connected client (one pipe connection, one <see cref="JsonRpc"/>).</summary>
internal sealed class ClientSession : IPickerClient, IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly JsonRpc _rpc;

    public ClientSession(int id, Stream stream, DaemonServer server)
    {
        Id = id;
        _stream = stream;
        _rpc = UixWire.CreateRpc(stream);
        _rpc.AddLocalRpcTarget(new DaemonRpcTarget(this, server), new JsonRpcTargetOptions { AllowNonPublicInvocation = false });
        Completion = _rpc.Completion.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public int Id { get; }

    public string ClientName { get; set; } = "(no hello)";

    /// <summary>Completes (never faults) when the connection ends.</summary>
    public Task Completion { get; }

    public void Start() => _rpc.StartListening();

    public Task NotifyHoverAsync(NodeSummary node) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerHover, new PickerHoverNotification { Node = node });

    public Task NotifyPickedAsync(NodeSummary node) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerPicked, new PickerPickedNotification { Node = node });

    public Task NotifyCancelledAsync(PickerCancelReason reason) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerCancelled, new PickerCancelledNotification { Reason = reason });

    public async ValueTask DisposeAsync()
    {
        _rpc.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }
}
