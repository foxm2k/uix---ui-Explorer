using System.IO.Pipes;
using StreamJsonRpc;
using Uix.Daemon.Events;
using Uix.Daemon.Picker;
using Uix.Daemon.Recorder;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Rpc;

/// <summary>One connected client (one pipe connection, one <see cref="JsonRpc"/>).</summary>
internal sealed class ClientSession : IPickerClient, IWatchClient, IRecorderClient, IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly JsonRpc _rpc;

    public ClientSession(int id, Stream stream, DaemonServer server)
    {
        Id = id;
        _stream = stream;
        _rpc = UixServerRpc.Create(stream);

        // A client that goes away (uix mcp at stdin EOF, a killed CLI) must not leave its requests running until their
        // own timeouts: their cancellation tokens fire when the connection closes (S9).
        _rpc.CancelLocallyInvokedMethodsWhenConnectionIsClosed = true;
        _rpc.AddLocalRpcTarget(new DaemonRpcTarget(this, server), new JsonRpcTargetOptions { AllowNonPublicInvocation = false });
        Completion = _rpc.Completion.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public int Id { get; }

    public string ClientName { get; set; } = "(no hello)";

    /// <summary>The pipe, for the client's process id (action guard, SPEC-PHASE4 §3.4 step 2).</summary>
    internal Stream Connection => _stream;

    /// <summary>Process id of the client, resolved on the first action; <c>null</c> = not yet or unknown.</summary>
    internal int? ClientProcessId { get; set; }

    internal bool ClientProcessResolved { get; set; }

    /// <summary>Completes (never faults) when the connection ends.</summary>
    public Task Completion { get; }

    public void Start() => _rpc.StartListening();

    public Task NotifyHoverAsync(NodeSummary node) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerHover, new PickerHoverNotification { Node = node });

    public Task NotifyPickedAsync(PickerPickedNotification notification) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerPicked, notification);

    public Task NotifyCancelledAsync(PickerCancelReason reason) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerCancelled, new PickerCancelledNotification { Reason = reason });

    public Task NotifyPausedAsync(int durationMs) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.PickerPaused, new PickerPausedNotification { DurationMs = durationMs });

    public Task NotifyTreeChangedAsync(TreeChangedNotification notification) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.TreeChanged, notification);

    public Task NotifyStepAsync(RecordedStep step) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.RecorderStep, new RecorderStepNotification { Step = step });

    public Task NotifyStepUpdatedAsync(RecordedStep step) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.RecorderStepUpdated, new RecorderStepUpdatedNotification { Step = step });

    public Task NotifyStateAsync(RecorderStateNotification state) =>
        _rpc.NotifyWithParameterObjectAsync(UixMethods.RecorderStateChanged, state);

    /// <summary>Upper bound for letting the client read what was sent last (e.g. <c>picker.cancelled</c> on shutdown).</summary>
    internal static readonly TimeSpan DrainTimeout = TimeSpan.FromMilliseconds(500);

    public async ValueTask DisposeAsync()
    {
        // Closing a named pipe right after writing can discard bytes the client has not read yet; wait (bounded)
        // until the client has drained the pipe, as Windows recommends before disconnecting a pipe server.
        await DrainAsync().ConfigureAwait(false);
        _rpc.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }

    private async Task DrainAsync()
    {
        if (_stream is not NamedPipeServerStream { IsConnected: true } pipe)
        {
            return;
        }

        try
        {
            await Task.Run(pipe.WaitForPipeDrain).WaitAsync(DrainTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or InvalidOperationException)
        {
            // Client gone or not reading: close anyway (the blocked drain ends when the handle is closed).
        }
    }
}
