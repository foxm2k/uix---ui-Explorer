using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Inspector.Bridge;

namespace Uix.Inspector.Tests;

/// <summary>A real daemon RPC host (pipe, StreamJsonRpc, picker/selector services) on a fake platform and element tree.</summary>
internal sealed class TestDaemon : IAsyncDisposable
{
    private readonly Task _run;
    private readonly StringWriter _log = new();

    /// <param name="screenshots">Report the <c>screenshot</c> capability and capture from <see cref="Screen"/> (S10).</param>
    /// <param name="recorder">Report the <c>recorder</c> capability; input comes from <see cref="Hooks"/> (S27).</param>
    public TestDaemon(string? pipeName = null, bool screenshots = false, bool recorder = false)
    {
        PipeName = pipeName ?? $"uix.test.{Guid.NewGuid():N}";
        string[] capabilities = ["picker", "tree", "fuzzy", "spatial", .. screenshots ? new[] { "screenshot" } : [], .. recorder ? new[] { "recorder" } : []];
        Server = new DaemonServer(
            new DaemonServerOptions(PipeName, "9.9.9-test", capabilities),
            Platform, Elements, new TextWriterLog(TextWriter.Synchronized(_log)), capture: screenshots ? Screen : null, recorder: recorder ? Hooks : null);
        _run = Server.RunAsync(CancellationToken.None);
    }

    public string PipeName { get; }

    /// <summary>Daemon log so far (for failure messages).</summary>
    public string LogText => _log.ToString();

    public FakePickerPlatform Platform { get; } = new();

    public FakeElementService Elements { get; } = new();

    public FakeScreenCapturePlatform Screen { get; } = new();

    /// <summary>Fake recorder hooks (S27): the test plays the user's clicks and keys.</summary>
    public FakeRecorderPlatform Hooks { get; } = new();

    public DaemonServer Server { get; }

    /// <summary>
    /// Connector for the bridge classes: connects to this daemon, never starts one. The daemon offers one waiting pipe instance at a
    /// time, so right after another connect the next one can take longer than the product's 300 ms on a saturated machine.
    /// </summary>
    public DaemonConnector Connector => async (_, ct) =>
    {
        var connection = await Uix.Client.DaemonConnection.ConnectAsync(
            new Uix.Client.UixClientOptions { PipeName = PipeName, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, ct);
        return new DaemonLink(connection.Stream, connection.DaemonWasStarted);
    };

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        await _run;
    }
}
