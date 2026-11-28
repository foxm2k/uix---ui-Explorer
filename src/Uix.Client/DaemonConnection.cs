using System.Diagnostics;
using System.IO.Pipes;

namespace Uix.Client;

/// <summary>
/// A raw, connected pipe to the daemon (NDJSON, no JSON-RPC layer). Used by <see cref="UixClient"/> and by components
/// that relay messages unchanged, such as the Inspector shell bridge.
/// </summary>
public sealed class DaemonConnection : IAsyncDisposable
{
    private DaemonConnection(NamedPipeClientStream stream, bool daemonWasStarted)
    {
        Stream = stream;
        DaemonWasStarted = daemonWasStarted;
    }

    /// <summary>Duplex pipe stream; the owner disposes it (or this connection).</summary>
    public NamedPipeClientStream Stream { get; }

    /// <summary>True if this call started the daemon.</summary>
    public bool DaemonWasStarted { get; }

    /// <summary>Connects to the daemon and starts it first if none is running and <see cref="UixClientOptions.AutoStart"/> is set.</summary>
    /// <exception cref="DaemonNotRunningException">No daemon is listening and none could be started.</exception>
    public static async Task<DaemonConnection> ConnectAsync(UixClientOptions? options = null, CancellationToken cancellationToken = default)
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

        return new DaemonConnection(stream, started);
    }

    public ValueTask DisposeAsync() => Stream.DisposeAsync();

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
}
