using System.Diagnostics;
using System.IO.Pipes;
using StreamJsonRpc;
using Uix.Protocol;
using Uix.Protocol.Dtos;

namespace Uix.Client;

/// <summary>.NET client for the Uix daemon: connect (with auto-start), call methods, receive notifications.</summary>
public sealed class UixClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _stream;
    private readonly JsonRpc _rpc;

    private UixClient(NamedPipeClientStream stream, bool daemonWasStarted)
    {
        _stream = stream;
        DaemonWasStarted = daemonWasStarted;
        _rpc = UixWire.CreateRpc(stream);
        _rpc.AddLocalRpcTarget(new NotificationTarget(this), new JsonRpcTargetOptions());
        Completion = _rpc.Completion.ContinueWith(static _ => { }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _rpc.StartListening();
    }

    public event Action<PickerHoverNotification>? PickerHover;

    public event Action<PickerPickedNotification>? PickerPicked;

    public event Action<PickerCancelledNotification>? PickerCancelled;

    public HelloResult Server { get; private set; } = null!;

    /// <summary>True if this client started the daemon.</summary>
    public bool DaemonWasStarted { get; }

    /// <summary>Completes (never faults) when the connection to the daemon ends.</summary>
    public Task Completion { get; }

    public static async Task<UixClient> ConnectAsync(UixClientOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new UixClientOptions();
        var started = false;
        var stream = await TryConnectAsync(options.PipeName, options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
        if (stream is null)
        {
            if (!options.AutoStart)
            {
                throw new DaemonNotRunningException($"No Uix daemon is listening on \\\\.\\pipe\\{options.PipeName}.");
            }

            StartDaemon(options);
            started = true;
            var deadline = Stopwatch.StartNew();
            while (stream is null && deadline.Elapsed < options.StartupTimeout)
            {
                stream = await TryConnectAsync(options.PipeName, options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
            }

            if (stream is null)
            {
                throw new DaemonNotRunningException(
                    $"The daemon was started but did not accept connections within {options.StartupTimeout.TotalSeconds:0}s. " +
                    "See %LOCALAPPDATA%\\Uix\\logs\\daemon.log.");
            }
        }

        var client = new UixClient(stream, started);
        try
        {
            client.Server = await client._rpc.InvokeWithParameterObjectAsync<HelloResult>(
                UixMethods.SystemHello,
                new HelloParams { Client = options.ClientName, ProtocolVersion = ProtocolInfo.Version },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return client;
    }

    public Task<TResult> InvokeAsync<TResult>(string method, object parameters, CancellationToken cancellationToken = default) =>
        _rpc.InvokeWithParameterObjectAsync<TResult>(method, parameters, cancellationToken);

    public Task PickerStartAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.PickerStart, new PickerStartParams(), cancellationToken);

    public Task PickerCancelAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.PickerCancel, new PickerCancelParams(), cancellationToken);

    public Task ShutdownAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync<EmptyResult>(UixMethods.SystemShutdown, new ShutdownParams(), cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _rpc.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }

    private static async Task<NamedPipeClientStream?> TryConnectAsync(string pipeName, TimeSpan timeout, CancellationToken ct)
    {
        var stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await stream.ConnectAsync(timeout, ct).ConfigureAwait(false);
            return stream;
        }
        catch (TimeoutException)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void StartDaemon(UixClientOptions options)
    {
        var exe = options.DaemonExecutablePath ?? Path.Combine(AppContext.BaseDirectory, "uix.exe");
        if (!File.Exists(exe))
        {
            throw new DaemonNotRunningException($"No Uix daemon is running and the daemon executable was not found at '{exe}'.");
        }

        options.Status?.Invoke($"starting daemon ({exe})");

        // ShellExecute (not CreateProcess with inherited handles): the daemon must not keep this process's
        // stdout/stderr pipes open, or callers waiting for our output would hang until the daemon exits.
        var startInfo = new ProcessStartInfo(exe, options.DaemonArguments)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        using var process = Process.Start(startInfo)
            ?? throw new DaemonNotRunningException($"Could not start '{exe}'.");
    }

    /// <summary>Receives server-to-client notifications.</summary>
    private sealed class NotificationTarget(UixClient owner)
    {
        [JsonRpcMethod(UixMethods.PickerHover, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerHover(PickerHoverNotification notification) => owner.PickerHover?.Invoke(notification);

        [JsonRpcMethod(UixMethods.PickerPicked, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerPicked(PickerPickedNotification notification) => owner.PickerPicked?.Invoke(notification);

        [JsonRpcMethod(UixMethods.PickerCancelled, UseSingleObjectParameterDeserialization = true)]
        public void OnPickerCancelled(PickerCancelledNotification notification) => owner.PickerCancelled?.Invoke(notification);
    }
}
