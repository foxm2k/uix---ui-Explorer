using System.IO.Pipes;
using System.Text.RegularExpressions;
using StreamJsonRpc;
using Uix.Platform.Windows;
using Uix.Protocol;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web;

/// <summary>An error answer of the extension (<see cref="BridgeErrorCodes"/>); never carries page content.</summary>
public sealed class BridgeException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>The bridge connection of a session ended (browser, extension or native host gone).</summary>
public sealed class BridgeClosedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One bridge connection as the session sees it (SPEC-PHASE6 §5.2): requests with a hard deadline, <c>tabs.changed</c> and the end
/// of the connection. Production: <see cref="JsonRpcBridgeChannel"/>; tests: fakes.
/// </summary>
public interface IBridgeChannel : IAsyncDisposable
{
    /// <summary>Sends a request and waits at most <paramref name="timeout"/>. Throws <see cref="TimeoutException"/>,
    /// <see cref="BridgeException"/> (error answer) or <see cref="BridgeClosedException"/>.</summary>
    Task<TResult> RequestAsync<TResult>(string method, object parameters, TimeSpan timeout, CancellationToken cancellationToken);

    Task NotifyAsync(string method, object parameters);

    /// <summary><c>tabs.changed</c> (<c>null</c> = all tabs).</summary>
    event Action<int?>? TabsChanged;

    /// <summary>Completes when the connection ends.</summary>
    Task Completion { get; }
}

/// <summary>A bridge connection over NDJSON JSON-RPC (<see cref="UixWire"/>); the daemon calls, the extension answers.</summary>
public sealed class JsonRpcBridgeChannel : IBridgeChannel
{
    private readonly JsonRpc _rpc;
    private readonly Target _target;
    private readonly Stream _stream;

    private JsonRpcBridgeChannel(Stream stream)
    {
        _stream = stream;
        _rpc = new JsonRpc(UixWire.CreateHandler(stream));
        _target = new Target(this);
        _rpc.AddLocalRpcTarget(_target, new JsonRpcTargetOptions { AllowNonPublicInvocation = false });
        _rpc.StartListening();
    }

    public event Action<int?>? TabsChanged;

    public Task Completion => _rpc.Completion;

    /// <summary>
    /// Starts JSON-RPC on an accepted connection and waits for <c>host.hello</c> and then <c>ext.hello</c> (the host repeats the
    /// extension's hello after a daemon restart). <see cref="TimeoutException"/> if either does not come in time.
    /// </summary>
    public static async Task<(JsonRpcBridgeChannel Channel, HostHello Host, ExtHello Extension)> AcceptAsync(
        Stream stream, TimeSpan helloTimeout, Func<HostHello, bool> acceptHost, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(acceptHost);
        var channel = new JsonRpcBridgeChannel(stream);
        try
        {
            var host = await channel._target.Host.Task.WaitAsync(helloTimeout, cancellationToken).ConfigureAwait(false);
            if (!acceptHost(host))
            {
                throw new UnauthorizedAccessException("The native host's hello does not fit its process.");
            }

            var extension = await channel._target.Extension.Task.WaitAsync(helloTimeout, cancellationToken).ConfigureAwait(false);
            return (channel, host, extension);
        }
        catch
        {
            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<TResult> RequestAsync<TResult>(string method, object parameters, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // No caller token on the call itself: a cancelled StreamJsonRpc request sends $/cancelRequest and still waits; the deadline is ours.
        try
        {
            return await _rpc.InvokeWithParameterObjectAsync<TResult>(method, parameters).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteInvocationException ex)
        {
            throw new BridgeException(ex.ErrorCode, ex.Message);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            throw new BridgeClosedException("The browser extension disconnected.", ex);
        }
        catch (RemoteRpcException ex)
        {
            throw new BridgeException(BridgeErrorCodes.Refused, $"Malformed answer of the browser extension ({ex.GetType().Name}).");
        }
    }

    public async Task NotifyAsync(string method, object parameters)
    {
        try
        {
            await _rpc.NotifyWithParameterObjectAsync(method, parameters).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            throw new BridgeClosedException("The browser extension disconnected.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // The wire handler leaves the stream open: the channel owns the pipe and closes it, so the native host sees the end.
        _rpc.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>The notifications the daemon accepts (<see cref="BridgeMethods.DaemonAccepts"/>); everything else is "method not found".</summary>
    private sealed class Target(JsonRpcBridgeChannel owner)
    {
        public TaskCompletionSource<HostHello> Host { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<ExtHello> Extension { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        [JsonRpcMethod(BridgeMethods.HostHello, UseSingleObjectParameterDeserialization = true)]
        public void OnHostHello(HostHello hello) => Host.TrySetResult(hello);

        /// <summary>The first one counts (the host sends it after its own hello; StreamJsonRpc may dispatch the two concurrently).</summary>
        [JsonRpcMethod(BridgeMethods.ExtHello, UseSingleObjectParameterDeserialization = true)]
        public void OnExtHello(ExtHello hello) => Extension.TrySetResult(hello);

        [JsonRpcMethod(BridgeMethods.TabsChanged, UseSingleObjectParameterDeserialization = true)]
        public void OnTabsChanged(TabsChanged changed) => owner.TabsChanged?.Invoke(changed?.TabId);
    }
}

/// <summary>
/// The bridge pipe <c>&lt;pipe&gt;.web</c> (SPEC-PHASE6 §4.1, §5.2): accepts only the current user, only clients whose image is a
/// native host, and only hosts whose browser (from <c>host.hello</c>) is a Chromium ancestor of the host process. The pipe knows
/// only bridge methods; the client pipe knows none of them (invariant 24).
/// </summary>
public sealed partial class WebBridgeServer : IAsyncDisposable
{
    /// <summary>How long a new connection may take to say hello.</summary>
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly WebOptions _options;
    private readonly Func<IBridgeChannel, HostHello, ExtHello, Task> _opened;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public WebBridgeServer(string pipeName, WebOptions options, Func<IBridgeChannel, HostHello, ExtHello, Task> opened, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pipeName);
        _pipeName = pipeName;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _opened = opened ?? throw new ArgumentNullException(nameof(opened));
        _log = log;
    }

    public string PipeName => _pipeName;

    public void Start() => _loop ??= Task.Run(() => AcceptLoopAsync(_stop.Token));

    /// <summary>
    /// Accepts host connections until disposed. A pipe that cannot be created (name held by another owner, ACL) is retried with a
    /// growing pause up to 30 s and logged once per outage; the loop itself never ends with an exception.
    /// </summary>
    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (failures++ == 0)
                {
                    _log?.Invoke($"web bridge: cannot create pipe {_pipeName} ({ex.GetType().Name}: {ex.Message}); retrying");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, failures)), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            if (failures > 0)
            {
                _log?.Invoke($"web bridge: pipe {_pipeName} available again");
                failures = 0;
            }

            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            _ = Task.Run(() => HandleAsync(pipe, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        var clientPid = ProcessInfo.PipeClientProcessId(pipe.SafePipeHandle) ?? 0;
        var image = clientPid == 0 ? null : ProcessInfo.Describe(clientPid)?.ImageName;
        if (image is null || !_options.HostImages.Contains(image))
        {
            _log?.Invoke($"web bridge: refused client {image ?? "?"} ({clientPid}): not a native host");
            await pipe.DisposeAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            var (channel, host, extension) = await JsonRpcBridgeChannel.AcceptAsync(pipe, HelloTimeout, h => Acceptable(h, clientPid), cancellationToken).ConfigureAwait(false);
            if (extension.BridgeVersion != BridgeInfo.Version)
            {
                _log?.Invoke($"web bridge: refused extension {extension.ExtensionVersion}: bridge version {extension.BridgeVersion}, daemon speaks {BridgeInfo.Version} (update the extension or Uix)");
                await channel.DisposeAsync().ConfigureAwait(false);
                return;
            }

            await _opened(channel, host, extension).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Never escapes: a misbehaving client costs its own connection only.
            if (!cancellationToken.IsCancellationRequested)
            {
                _log?.Invoke($"web bridge: refused client {image} ({clientPid}): {(ex is TimeoutException ? "no hello" : ex.GetType().Name)}");
            }

            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private bool Acceptable(HostHello hello, int clientPid)
    {
        if (!ExtensionOrigin().IsMatch(hello.Origin ?? "") || hello.BrowserPid <= 0)
        {
            return false;
        }

        if (!_options.RequireBrowserAncestor)
        {
            return true;
        }

        return ProcessInfo.AncestorChain(clientPid).Any(a => a.ProcessId == hello.BrowserPid && _options.BrowserImages.Contains(a.ImageName));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"web bridge: accept loop ended with {ex.GetType().Name}"); // stopping anyway
            }
        }

        _stop.Dispose();
    }

    [GeneratedRegex("^chrome-extension://[a-p]{32}/$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionOrigin();
}
