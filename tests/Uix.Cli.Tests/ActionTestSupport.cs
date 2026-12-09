using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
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
    public const string MsaaProcess = "Uix.TestApp.Msaa.exe";
    public const string SapProcess = "Uix.TestApp.Sap.exe";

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
    public static Task<ActionDaemon> StartAsync(string directory, params string[] options) =>
        StartCoreAsync(directory, [WpfProcess, WinFormsProcess, MsaaProcess], ["--no-hardware", .. options]);

    /// <summary>A daemon that may use <c>SendInput</c>: only for hardware dry runs and the <c>UIX_TEST_INPUT=1</c> tests.</summary>
    public static Task<ActionDaemon> StartWithHardwareAsync(string directory, params string[] options) =>
        StartCoreAsync(directory, [WpfProcess, WinFormsProcess, MsaaProcess], options);

    /// <summary>A read-only daemon (no <c>--allow-actions</c>) on a private pipe: AK-G1, dry runs only.</summary>
    public static Task<ActionDaemon> StartReadOnlyAsync(string directory) => StartCoreAsync(directory, null, []);

    /// <summary>
    /// A daemon for Java actions on the Swing TestApp (S21b): <c>java.exe</c> is on the allowlist, so the policy file must confine it to
    /// <c>techs: ["java"]</c> and <c>modes: ["semantic"]</c>; no hardware input. Selectors must be anchored at the TestApp's window with
    /// its unique title (another Java application of the user runs in <c>java.exe</c> too). Never use it without such a policy.
    /// </summary>
    /// <param name="hardware">Allows hardware input in the daemon (only for dry runs of the D2 mode choice; nothing is sent).</param>
    public static Task<ActionDaemon> StartForSwingAsync(string directory, string policyFile, bool hardware = false, params string[] options) =>
        StartCoreAsync(directory, ["java.exe"], [.. hardware ? Array.Empty<string>() : ["--no-hardware"], "--policy", policyFile, .. options]);

    /// <summary>
    /// A daemon for CDP actions on the private test Edge (S21a): <c>msedge.exe</c> is on the allowlist, so the policy file must confine
    /// it to the test server's origins (<c>allowedOrigins</c>), <c>techs: ["cdp"]</c> and <c>modes: ["semantic"]</c>; no hardware input.
    /// Selectors must be anchored at the test page's window. Never use it without such a policy (the user's Edge is msedge.exe too).
    /// </summary>
    public static Task<ActionDaemon> StartForTestBrowserAsync(string directory, string policyFile, params string[] options) =>
        StartCoreAsync(directory, ["msedge.exe"], ["--no-hardware", "--policy", policyFile, .. options]);

    /// <summary>
    /// A daemon for SAP actions on the test COM app (S30b): only <c>Uix.TestApp.Sap.exe</c> on the allowlist, the policy file confines
    /// it to <c>techs: ["sap"]</c>, no hardware input; the SAP test profile <c>UIX_SAP_TEST_ROT</c> points the driver at the app's ROT
    /// entry (no registry, no SAP GUI). Without <paramref name="policyFile"/> the daemon is read-only.
    /// </summary>
    public static Task<ActionDaemon> StartForSapAsync(string directory, string rotName, string? policyFile)
    {
        var environment = new Dictionary<string, string> { ["UIX_SAP_TEST_ROT"] = rotName };
        return policyFile is null
            ? StartCoreAsync(directory, null, [], environment)
            : StartCoreAsync(directory, [SapProcess], ["--no-hardware", "--policy", policyFile], environment);
    }

    /// <param name="processes">The allowlist; <c>null</c> = a read-only daemon (no <c>--allow-actions</c>, no audit log).</param>
    private static async Task<ActionDaemon> StartCoreAsync(
        string directory, string[]? processes, string[] options, IReadOnlyDictionary<string, string>? environment = null)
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
        string[] actions = processes is null ? [] : ["--allow-actions", "--audit-log", audit, .. processes.SelectMany(p => new[] { "--allow-process", p })];
        foreach (var arg in new[] { "daemon", "--pipe", pipe, "--exit-with", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) }
                     .Concat(actions).Concat(options))
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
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
        Wait.UntilAsync(() => Lines().Contains(line), timeout ?? TimeSpan.FromSeconds(5), () => $"action log line '{line}' (log at the timeout: {string.Join(" | ", Lines())})");
}

/// <summary>Cursor and foreground, plus a hook-based watch for physical input that would invalidate the comparison.</summary>
internal sealed class DesktopGuard : IAsyncDisposable
{
    private readonly Win32UiThread _ui;
    private readonly UserInputWatch _watch;

    private DesktopGuard(Win32UiThread ui, UserInputWatch watch)
    {
        _ui = ui;
        _watch = watch;
    }

    public static async Task<DesktopGuard> StartAsync()
    {
        var ui = await Win32UiThread.StartAsync("Uix.Test.Guard");
        return new DesktopGuard(ui, await UserInputWatch.StartAsync(ui));
    }

    public (ScreenPoint Cursor, nint Foreground, int Inputs) Snapshot() =>
        (ForegroundControl.CursorPosition(), ForegroundControl.ForegroundWindow(), _watch.Count);

    /// <param name="target">The target's process: Windows may bring its window to the front after a UIA pattern call (S20).</param>
    /// <param name="strict">The foreground must not change at all (CDP: page events never activate a window).</param>
    public void AssertUnchanged((ScreenPoint Cursor, nint Foreground, int Inputs) before, string method, int target, bool strict = false)
    {
        var after = Snapshot();
        if (after.Inputs != before.Inputs)
        {
            TestContext.Current.SendDiagnosticMessage($"{method}: physical input during the action, cursor/foreground not compared");
            return;
        }

        Assert.True(before.Cursor == after.Cursor, $"{method} moved the cursor from {before.Cursor} to {after.Cursor}");
        if (before.Foreground != after.Foreground)
        {
            Assert.False(strict, $"{method} changed the foreground window");
            var now = ForegroundControl.ForegroundProcessId();
            Assert.True(now == target, $"{method} brought another application to the front (pid {now})");
            TestContext.Current.SendDiagnosticMessage($"{method}: Windows activated the target's own window after the UIA call");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _watch.DisposeAsync();
        _ui.Dispose();
    }
}
