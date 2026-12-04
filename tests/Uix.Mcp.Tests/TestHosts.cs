using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared.Mcp;

namespace Uix.Mcp.Tests;

/// <summary>A real daemon RPC host (pipe, StreamJsonRpc, picker/selector/highlight services) on a fake platform and tree.</summary>
internal sealed class TestDaemon : IAsyncDisposable
{
    private readonly Task _run;
    private readonly StringWriter _log = new();
    private int _disposed;

    public TestDaemon(string? pipeName = null)
    {
        PipeName = pipeName ?? $"uix.test.{Guid.NewGuid():N}";
        Server = new DaemonServer(
            new DaemonServerOptions(PipeName, "9.9.9-test", ["picker", "tree", "properties", "selectors", "highlight", "generator", "screenshot"]),
            Platform, Elements, new TextWriterLog(TextWriter.Synchronized(_log)), Highlight, Screen);
        _run = Server.RunAsync(CancellationToken.None);
    }

    public string PipeName { get; }

    public string LogText => _log.ToString();

    public FakePickerPlatform Platform { get; } = new();

    public FakeElementService Elements { get; } = new();

    public FakeHighlightPlatform Highlight { get; } = new();

    public FakeScreenCapturePlatform Screen { get; } = new();

    public DaemonServer Server { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await Server.DisposeAsync();
            await _run;
        }
    }
}

/// <summary><see cref="McpHost"/> in this process on anonymous pipes (the same byte streams as stdio).</summary>
internal sealed class InProcessMcp : IAsyncDisposable
{
    private readonly AnonymousPipeClientStream _serverInput;
    private readonly AnonymousPipeClientStream _serverOutput;
    private readonly StringWriter _log = new();

    private InProcessMcp(string pipeName, TimeSpan? callBudget, IReadOnlyList<string>? actions)
    {
        var toServer = new AnonymousPipeServerStream(PipeDirection.Out);
        _serverInput = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
        var fromServer = new AnonymousPipeServerStream(PipeDirection.In);
        _serverOutput = new AnonymousPipeClientStream(PipeDirection.Out, fromServer.ClientSafePipeHandle);
        Client = new McpTestClient(toServer, fromServer);
        var options = new McpHostOptions
        {
            Client = new UixClientOptions { ClientName = "uix-mcp-test", PipeName = pipeName, AutoStart = false },
            Log = TextWriter.Synchronized(_log),
            Verbose = true,
            CallBudget = callBudget,
            ActionProcesses = actions,
        };
        Run = Task.Run(async () =>
        {
            try
            {
                return await McpHost.RunAsync(_serverInput, _serverOutput, options, CancellationToken.None);
            }
            finally
            {
                // Like the end of the uix mcp process: the client sees the end of the output.
                await _serverOutput.DisposeAsync();
            }
        });
    }

    public McpTestClient Client { get; }

    /// <summary>Exit code of <see cref="McpHost.RunAsync"/>.</summary>
    public Task<int> Run { get; }

    public string LogText => _log.ToString();

    /// <summary>The <c>result</c> of <c>initialize</c>.</summary>
    public System.Text.Json.JsonElement InitializeResult { get; private set; }

    /// <param name="actions"><c>--allow-actions --allow-process ...</c>; <c>null</c> = read-only.</param>
    public static async Task<InProcessMcp> StartAsync(string pipeName, CancellationToken ct, TimeSpan? callBudget = null, IReadOnlyList<string>? actions = null)
    {
        var mcp = new InProcessMcp(pipeName, callBudget, actions);
        mcp.InitializeResult = await mcp.Client.InitializeAsync(ct);
        return mcp;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.CloseInputAsync();
        try
        {
            await Run.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await Client.DisposeAsync();
            await _serverInput.DisposeAsync();
        }
    }
}

/// <summary>
/// A "daemon" on a real pipe that never answers anything except (optionally) <c>system.hello</c> – the hung or broken daemon
/// that the client-side budget and the EOF handling of <c>uix mcp</c> must survive.
/// </summary>
internal sealed class MuteDaemon : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;
    private readonly bool _answerHello;

    public MuteDaemon(bool answerHello)
    {
        _answerHello = answerHello;
        _accept = Task.Run(AcceptAsync);
    }

    public string PipeName { get; } = $"uix.test.mute.{Guid.NewGuid():N}";

    /// <summary>Methods received, in order (including <c>$/cancelRequest</c>).</summary>
    public ConcurrentQueue<string> Received { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _accept.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AcceptAsync()
    {
        var connections = new List<Task>();
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                connections.Add(Task.Run(() => ServeAsync(pipe)));
            }
        }
        catch (OperationCanceledException)
        {
        }

        await Task.WhenAll(connections);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            try
            {
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    using var message = JsonDocument.Parse(line);
                    var method = message.RootElement.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
                    Received.Enqueue(method);
                    if (method == "system.hello" && _answerHello)
                    {
                        var id = message.RootElement.GetProperty("id").GetRawText();
                        var response = "{\"jsonrpc\":\"2.0\",\"id\":" + id +
                                       ",\"result\":{\"serverVersion\":\"mute\",\"protocolVersion\":1,\"drivers\":[],\"capabilities\":[]}}\n";
                        await pipe.WriteAsync(Encoding.UTF8.GetBytes(response), _stop.Token);
                        await pipe.FlushAsync(_stop.Token);
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }
    }
}
