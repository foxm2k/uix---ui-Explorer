using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Uix.Tests.Shared.Mcp;

/// <summary>Result of <c>tools/call</c>: the text content, <c>isError</c> and the structured content.</summary>
/// <param name="Content">Every content block of the result (text and, for screenshots, image).</param>
internal sealed record McpToolResult(string Text, bool IsError, JsonElement? Structured, JsonElement[]? Content = null);

/// <summary>
/// Minimal MCP client on raw streams (in-memory pipes or a child's stdio). It reads the server's output byte-wise and
/// checks the stdio rules on every line (SPEC §7, S9): UTF-8 without BOM, LF-terminated, no CR, each line one JSON-RPC 2.0
/// object. Violations are collected in <see cref="WireViolations"/> rather than thrown, so a test can assert on them.
/// </summary>
internal sealed class McpTestClient : IAsyncDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Stream _toServer;
    private readonly Stream _fromServer;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Task _reader;
    private long _nextId;
    private bool _inputClosed;

    public McpTestClient(Stream toServer, Stream fromServer)
    {
        _toServer = toServer;
        _fromServer = fromServer;
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>Every line the server wrote, in order.</summary>
    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentQueue<string> WireViolations { get; } = new();

    public ConcurrentQueue<JsonElement> Notifications { get; } = new();

    /// <summary>Completes when the server's output ends.</summary>
    public Task OutputClosed => _reader;

    public async Task<JsonElement> InitializeAsync(CancellationToken ct = default)
    {
        var result = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "uix-tests", ["version"] = "1.0" },
        }, ct: ct);
        await NotifyAsync("notifications/initialized", ct);
        return result.GetProperty("result");
    }

    public async Task<JsonElement[]> ListToolsAsync(CancellationToken ct = default)
    {
        var response = await RequestAsync("tools/list", new JsonObject(), ct: ct);
        return response.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
    }

    public async Task<McpToolResult> CallToolAsync(string name, JsonObject? arguments = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var response = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments ?? new JsonObject() }, timeout, ct);
        if (response.TryGetProperty("error", out var error))
        {
            throw new InvalidOperationException($"tools/call {name} failed with a JSON-RPC error: {error}");
        }

        var result = response.GetProperty("result");
        var text = string.Concat(result.GetProperty("content").EnumerateArray()
            .Where(c => c.GetProperty("type").GetString() == "text")
            .Select(c => c.GetProperty("text").GetString()));
        var isError = result.TryGetProperty("isError", out var e) && e.GetBoolean();
        JsonElement? structured = result.TryGetProperty("structuredContent", out var s) ? s.Clone() : null;
        return new McpToolResult(text, isError, structured, result.GetProperty("content").EnumerateArray().Select(c => c.Clone()).ToArray());
    }

    /// <summary>Sends a request and returns the whole response object (<c>result</c> or <c>error</c>).</summary>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = pending;
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, ct);
        try
        {
            return await pending.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(30), ct);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"No response to '{method}' (id {id}) within {(timeout ?? TimeSpan.FromSeconds(30)).TotalSeconds:0} s.");
        }
    }

    /// <summary>Sends a request without waiting for the response (e.g. a call that is interrupted by EOF).</summary>
    public async Task<long> SendRequestAsync(string method, JsonNode? parameters, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        _pending[id] = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, ct);
        return id;
    }

    public Task NotifyAsync(string method, CancellationToken ct = default) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }, ct);

    public Task NotifyAsync(string method, JsonNode parameters, CancellationToken ct = default) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters }, ct);

    /// <summary>Closes the server's input (EOF), like an MCP host that shuts the server down.</summary>
    public async Task CloseInputAsync()
    {
        await _writeGate.WaitAsync();
        try
        {
            if (!_inputClosed)
            {
                _inputClosed = true;
                await _toServer.DisposeAsync();
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseInputAsync();
        await _fromServer.DisposeAsync();
        try
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException)
        {
        }
    }

    private async Task SendAsync(JsonObject message, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await _writeGate.WaitAsync(ct);
        try
        {
            await _toServer.WriteAsync(bytes, ct);
            await _toServer.FlushAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        var line = new MemoryStream();
        var first = true;
        try
        {
            while (true)
            {
                var read = await _fromServer.ReadAsync(buffer);
                if (read == 0)
                {
                    break;
                }

                for (var i = 0; i < read; i++)
                {
                    if (first)
                    {
                        first = false;
                        if (read - i >= 3 && buffer[i] == 0xEF && buffer[i + 1] == 0xBB && buffer[i + 2] == 0xBF)
                        {
                            WireViolations.Enqueue("output starts with a UTF-8 BOM");
                        }
                    }

                    if (buffer[i] == (byte)'\n')
                    {
                        OnLine(line.ToArray());
                        line.SetLength(0);
                    }
                    else
                    {
                        line.WriteByte(buffer[i]);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed.
        }

        if (line.Length > 0)
        {
            WireViolations.Enqueue($"unterminated last line: {Encoding.UTF8.GetString(line.ToArray())}");
        }

        foreach (var pending in _pending.Values)
        {
            pending.TrySetException(new IOException("The server's output ended."));
        }
    }

    private void OnLine(byte[] bytes)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            WireViolations.Enqueue("line is not valid UTF-8");
            return;
        }

        Lines.Enqueue(text);
        if (text.Contains('\r', StringComparison.Ordinal))
        {
            WireViolations.Enqueue($"line contains CR: {text}");
        }

        JsonElement message;
        try
        {
            using var document = JsonDocument.Parse(text);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            WireViolations.Enqueue($"line is not JSON: {text}");
            return;
        }

        if (message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0")
        {
            WireViolations.Enqueue($"line is not a JSON-RPC 2.0 message: {text}");
            return;
        }

        if (message.TryGetProperty("id", out var id) && (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _)))
        {
            if (id.ValueKind != JsonValueKind.Number || !_pending.TryRemove(id.GetInt64(), out var pending))
            {
                WireViolations.Enqueue($"response to an unknown id: {text}");
                return;
            }

            pending.TrySetResult(message);
        }
        else
        {
            Notifications.Enqueue(message);
        }
    }
}

/// <summary><c>uix.exe mcp</c> as a child process with redirected stdio (like an MCP host starts it).</summary>
internal sealed class McpProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _stderr = new();

    private McpProcess(Process process)
    {
        _process = process;
        Client = new McpTestClient(process.StandardInput.BaseStream, process.StandardOutput.BaseStream);
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (_stderr)
                {
                    _stderr.AppendLine(e.Data);
                }
            }
        };
        _process.BeginErrorReadLine();
    }

    public McpTestClient Client { get; }

    public int Id => _process.Id;

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    public string Stderr
    {
        get
        {
            lock (_stderr)
            {
                return _stderr.ToString();
            }
        }
    }

    public static McpProcess Start(params string[] extraArguments)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("mcp");
        foreach (var argument in extraArguments)
        {
            start.ArgumentList.Add(argument);
        }

        return new McpProcess(Process.Start(start) ?? throw new InvalidOperationException("uix mcp did not start"));
    }

    /// <summary>Closes stdin and measures how long the process takes to exit (<c>null</c>: still running after <paramref name="limit"/>).</summary>
    public async Task<TimeSpan?> CloseInputAndWaitForExitAsync(TimeSpan limit)
    {
        var sw = Stopwatch.StartNew();
        await Client.CloseInputAsync();
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await _process.WaitForExitAsync(timeout.Token);
            return sw.Elapsed;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        await Client.DisposeAsync();
        _process.Dispose();
    }
}
