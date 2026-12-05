using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using Uix.Client;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon.Actions;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Fakes;

/// <summary>Process and window facts for the action guard, all in memory.</summary>
internal sealed class FakeActionPlatform : IActionPlatform
{
    public const int Medium = 0x2000;
    public const int High = 0x3000;
    public const int Low = 0x1000;
    public const int ClientPid = 777;
    public const int AppPid = 4242;
    public const long AppWindow = 0x1000;

    public FakeActionPlatform()
    {
        Processes[ClientPid] = new ProcessFacts(ClientPid, "client.exe", @"C:\Tools\client.exe", Medium);
        SetApp("fake.exe");
        Windows[AppWindow] = AppPid;
    }

    public int DaemonIntegrity { get; set; } = Medium;

    public ConcurrentDictionary<int, ProcessFacts> Processes { get; } = new();

    public ConcurrentDictionary<long, int> Windows { get; } = new();

    /// <summary>What <see cref="ClientProcessId"/> reports; <c>null</c> = unknown.</summary>
    public int? Client { get; set; } = ClientPid;

    public NodeBounds VirtualScreen { get; set; } = new(0, 0, 1920, 1080);

    public void SetApp(string name, int integrity = Medium, int parent = 0) =>
        Processes[AppPid] = new ProcessFacts(AppPid, name, $@"C:\Apps\{name}", integrity, parent);

    public void SetClient(int integrity, bool appContainer = false) =>
        Processes[ClientPid] = Processes[ClientPid] with { IntegrityLevel = integrity, IsAppContainer = appContainer };

    public ProcessFacts? DescribeProcess(int processId) => Processes.TryGetValue(processId, out var facts) ? facts : null;

    public int? ClientProcessId(Stream connection) => Client;

    public int ProcessOfWindow(long windowHandle) => Windows.TryGetValue(windowHandle, out var pid) ? pid : 0;
}

internal sealed class FakeExecutors(FakeActionDriver driver) : IActionExecutors
{
    public IActionExecutor? Semantic(string tech) => driver;

    public IActionExecutor? Hardware => driver;
}

/// <summary>A daemon with the action pipeline over the fake tree (<c>e:100+</c> buttons of <c>fake.exe</c>), on a private pipe.</summary>
internal sealed class ActionHarness : IAsyncDisposable
{
    private readonly Task _run;
    private readonly StringWriter _logText = new();
    private readonly TextWriterLog _log;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-action-tests", Guid.NewGuid().ToString("N"));

    public ActionHarness(ActionPolicy policy, Action<FakeActionPlatform>? setup = null, bool withExecutors = true, Recorder.IRecorderPlatform? recorder = null)
    {
        Directory.CreateDirectory(_directory);
        AuditPath = Path.Combine(_directory, "actions.log");
        _log = new TextWriterLog(_logText);
        setup?.Invoke(Platform);
        var composition = new ActionComposition(
            policy with { Audit = policy.Audit with { Path = AuditPath } },
            Platform,
            [Driver],
            withExecutors
                ? _ =>
                {
                    Interlocked.Increment(ref _factoryCalls);
                    return new FakeExecutors(Driver);
                }
                : null);
        Server = new DaemonServer(new DaemonServerOptions(Pipe, "9.9.9-test", ["actions"]), Picker, Elements, _log, actions: composition, recorder: recorder);
        _run = Server.RunAsync(CancellationToken.None);
    }

    private int _factoryCalls;

    public string Pipe { get; } = $"uix.test.{Guid.NewGuid():N}";

    public FakeElementService Elements { get; } = new();

    public FakePickerPlatform Picker { get; } = new();

    public FakeActionDriver Driver { get; } = new();

    public FakeActionPlatform Platform { get; } = new();

    public DaemonServer Server { get; }

    public string AuditPath { get; }

    public int FactoryCalls => Volatile.Read(ref _factoryCalls);

    public string DaemonLog
    {
        get
        {
            lock (_logText)
            {
                return _logText.ToString();
            }
        }
    }

    public string AuditText => File.Exists(AuditPath) ? File.ReadAllText(AuditPath) : "";

    public static ActionPolicy Allow(params string[] processes) =>
        new() { Enabled = true, AllowedProcesses = processes.Select(p => ProcessRule.Parse(p, allowConfirmation: true)).ToArray() };

    public FakeNode Node(string elementId) =>
        (FakeNode)Elements.ResolveNodeAsync(elementId, CancellationToken.None).GetAwaiter().GetResult();

    public Task<UixClient> ConnectAsync() =>
        UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "action-test", PipeName = Pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) },
            TestContext.Current.CancellationToken);

    public async Task<ActionResult> InvokeAsync(string method, object parameters)
    {
        await using var client = await ConnectAsync();
        return await client.InvokeAsync<ActionResult>(method, parameters, TestContext.Current.CancellationToken);
    }

    /// <summary>Sends one raw request and returns the raw response line (for full-text searches and error data).</summary>
    public async Task<string> RawAsync(string method, string paramsJson)
    {
        await using var raw = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(TestContext.Current.CancellationToken);
        await raw.WriteAsync(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""" + "\n"), TestContext.Current.CancellationToken);
        await raw.FlushAsync(TestContext.Current.CancellationToken);
        using var reader = new StreamReader(raw, Encoding.UTF8, leaveOpen: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("no response");
    }

    public async ValueTask DisposeAsync()
    {
        Server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _log.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public override string ToString() => new StringBuilder().Append("audit: ").Append(AuditText).Append(" log: ").Append(DaemonLog).ToString();
}
