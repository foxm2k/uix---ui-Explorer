using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// A real <c>uix.exe daemon</c> with actions for the TestApps only, on a private pipe and with <c>--exit-with</c> the test host
/// (SPEC-PHASE4 §14, CLAUDE.md): it never outlives the test run and never touches the session's daemon.
/// </summary>
internal sealed class ActionDaemon : IDisposable
{
    public const string WpfProcess = "Uix.TestApp.Wpf.exe";
    public const string WinFormsProcess = "Uix.TestApp.WinForms.exe";

    private readonly Process _process;
    private readonly StringBuilder _log = new();
    private int _disposed;

    private ActionDaemon(string pipe, string auditPath, Process process)
    {
        Pipe = pipe;
        AuditPath = auditPath;
        _process = process;
    }

    public string Pipe { get; }

    public string AuditPath { get; }

    public string Log
    {
        get
        {
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    /// <summary>A daemon that can never send hardware input (<c>--no-hardware</c>): semantic actions and dry runs only.</summary>
    public static Task<ActionDaemon> StartAsync(string directory, params string[] options) => StartCoreAsync(directory, ["--no-hardware", .. options]);

    /// <summary>A daemon that may use <c>SendInput</c>: only for hardware dry runs and the <c>UIX_TEST_INPUT=1</c> tests.</summary>
    public static Task<ActionDaemon> StartWithHardwareAsync(string directory, params string[] options) => StartCoreAsync(directory, options);

    private static async Task<ActionDaemon> StartCoreAsync(string directory, string[] options)
    {
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var audit = Path.Combine(directory, $"actions-{Guid.NewGuid():N}.log");
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
                 {
                     "daemon", "--pipe", pipe, "--exit-with", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                     "--allow-actions", "--allow-process", WpfProcess, "--allow-process", WinFormsProcess, "--audit-log", audit,
                 }.Concat(options))
        {
            start.ArgumentList.Add(arg);
        }

        var daemon = new ActionDaemon(pipe, audit, Process.Start(start)!);
        daemon._process.ErrorDataReceived += (_, e) =>
        {
            lock (daemon._log)
            {
                daemon._log.AppendLine(e.Data);
            }
        };
        daemon._process.BeginErrorReadLine();
        var deadline = Stopwatch.StartNew();
        while (CliDesktopTests.Uix("status", "--pipe", pipe).Exit != 0)
        {
            Assert.False(daemon._process.HasExited, "the action daemon ended: " + daemon.Log);
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(20), "the action daemon did not come up");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        return daemon;
    }

    public Task<UixClient> ConnectAsync() => UixClient.ConnectAsync(
        new UixClientOptions { ClientName = "cli-action-test", PipeName = Pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
        TestContext.Current.CancellationToken);

    /// <summary>One request over a raw pipe connection: the whole response line (error data included).</summary>
    public async Task<JsonElement> RawAsync(string method, string paramsJson)
    {
        await using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(TestContext.Current.CancellationToken);
        var request = Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""" + "\n");
        await pipe.WriteAsync(request, TestContext.Current.CancellationToken);
        await pipe.FlushAsync(TestContext.Current.CancellationToken);
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        var line = await reader.ReadLineAsync(TestContext.Current.CancellationToken) ?? throw new IOException("no response");
        using var document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    /// <summary><c>error.data.reason</c> of a raw response (<c>null</c> without one).</summary>
    public static string? Reason(JsonElement response) =>
        response.TryGetProperty("error", out var error) && error.TryGetProperty("data", out var data) && data.TryGetProperty("reason", out var reason)
            ? reason.GetString()
            : null;

    public static int? Code(JsonElement response) =>
        response.TryGetProperty("error", out var error) ? error.GetProperty("code").GetInt32() : null;

    public string Audit()
    {
        using var stream = new FileStream(AuditPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit(5000);
        }

        _process.Dispose();
    }
}

/// <summary>The action log a TestApp writes with <c>--action-log PATH</c> (one line per reaction, never typed text).</summary>
internal sealed class ActionLogFile(string path)
{
    public string Path { get; } = path;

    public IReadOnlyList<string> Lines()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(20);
            }
        }
    }

    public Task WaitForAsync(string line, TimeSpan? timeout = null) =>
        Wait.UntilAsync(() => Lines().Contains(line), timeout ?? TimeSpan.FromSeconds(5), $"action log line '{line}' (log: {string.Join(" | ", Lines())})");
}
