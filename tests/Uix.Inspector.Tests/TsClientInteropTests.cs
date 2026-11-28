using System.Diagnostics;
using Uix.Inspector.DevBridge;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// The web client stack (<c>src/inspector-web/src</c>: ConnectionManager, JsonRpcClient, WebSocketTransport) against the
/// real shell dev bridge and the real daemon RPC host (StreamJsonRpc, NDJSON pipe): hello, requests, error codes with
/// data, <c>$/cancelRequest</c> and notifications. Runs <c>scripts/interop-check.ts</c> with Node's TypeScript support.
/// </summary>
public sealed class TsClientInteropTests : IAsyncDisposable
{
    private const string Origin = "http://localhost:5173";
    private readonly TestDaemon _daemon = new();
    private readonly DevWebSocketServer _bridge;

    public TsClientInteropTests()
    {
        _bridge = new DevWebSocketServer(0, Origin, _daemon.Connector);
        _bridge.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _bridge.DisposeAsync();
        await _daemon.DisposeAsync();
    }

    [Fact]
    public async Task Web_client_speaks_the_daemon_protocol_through_the_dev_bridge()
    {
        var node = FindNode();
        if (node is null)
        {
            Assert.Skip("Node.js is not on PATH (needed for the inspector-web build as well).");
        }

        var serverSawCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _daemon.Elements.BeforeFind = async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                serverSawCancel.TrySetResult();
                throw;
            }
        };

        var start = new ProcessStartInfo(node, [Path.Combine("scripts", "interop-check.ts"), _bridge.BridgeUri.ToString(), _bridge.Token, Origin])
        {
            WorkingDirectory = Path.Combine(RepoPaths.Root, "src", "inspector-web"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["NODE_NO_WARNINGS"] = "1";
        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        var output = new List<string>();
        string Details() => $"{string.Join('\n', output)}\n{(stderr.IsCompleted ? stderr.Result : "")}\ndaemon log:\n{_daemon.LogText}";
        try
        {
            while (await process.StandardOutput.ReadLineAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct) is { } line)
            {
                output.Add(line);
                Assert.False(line.StartsWith("FAIL", StringComparison.Ordinal), Details());
                if (line == "CANCEL_SENT")
                {
                    // StreamJsonRpc must have cancelled the server-side token of the hanging selector.validate.
                    await serverSawCancel.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                    _daemon.Elements.BeforeFind = null;
                }
                else if (line == "PICKER_STARTED")
                {
                    _daemon.Platform.Input!.Move(5, 150);
                    await Wait.UntilAsync(() => !_daemon.Platform.Shown.IsEmpty, because: "the daemon should process the move");
                    _daemon.Platform.Input.Click(5, 150);
                }
            }

            await process.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await stderr;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }

        Assert.True(process.ExitCode == 0, $"exit {process.ExitCode}\n{Details()}");
        Assert.Equal(
            ["STEP hello", "STEP requests", "STEP errors", "CANCEL_SENT", "STEP cancel", "PICKER_STARTED", "STEP notifications"],
            output.Take(7));
        Assert.Equal("PICKED window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\"]", output[^1]);
    }

    /// <summary>The checked-in protocol.ts is exactly what the generator produces (no hand edits behind the hash header).</summary>
    [Fact]
    public async Task Generated_protocol_ts_is_exactly_the_generator_output()
    {
        var node = FindNode();
        var web = Path.Combine(RepoPaths.Root, "src", "inspector-web");
        if (node is null || !Directory.Exists(Path.Combine(web, "node_modules", "json-schema-to-typescript")))
        {
            Assert.Skip("Node.js or the inspector-web node_modules are missing (npm --prefix src/inspector-web ci).");
        }

        var start = new ProcessStartInfo(node, [Path.Combine("scripts", "generate-protocol.mjs"), "--check"])
        {
            WorkingDirectory = web,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.True(process.ExitCode == 0,
            $"protocol.ts differs from the generator output. Run: dotnet run --project tools/SchemaExport\n{await stdout}\n{await stderr}");
    }

    private static string? FindNode()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(dir.Trim(), "node.exe");
            if (dir.Length > 0 && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
