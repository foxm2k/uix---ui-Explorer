using System.Diagnostics;
using Uix.Client;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S8, SPEC §8: daemon start ≤ 1 s and RAM &lt; 150 MB when idle, measured on the real <c>uix.exe daemon</c>.
/// "Start" = process launch until the pipe answers <c>system.hello</c> (UIA, overlay thread and hooks thread ready).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliNfrDesktopTests : IDisposable
{
    private static readonly TimeSpan StartBudget = TimeSpan.FromSeconds(1);
    private const long IdleRamBudget = 150L * 1024 * 1024;

    public CliNfrDesktopTests() => CliDesktopTests.StopDaemon();

    [Fact]
    public async Task Daemon_starts_within_one_second_and_stays_below_150_MB_when_idle()
    {
        var ct = TestContext.Current.CancellationToken;

        // Warm the OS file cache once (the first start after a build reads all assemblies from disk).
        await (await StartAndConnectAsync(ct)).Client.DisposeAsync();
        CliDesktopTests.StopDaemon();

        var timings = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            var (elapsed, probe) = await StartAndConnectAsync(ct);
            timings.Add(elapsed.TotalMilliseconds);

            // Typical use before the stop: lanes for several processes (a desktop-wide search).
            var pid = DaemonPid();
            await probe.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", MaxResults = 5 }, ct);
            await probe.DisposeAsync();
            CliDesktopTests.StopDaemon();
            await AssertProcessGoneAsync(pid);
        }

        timings.Sort();
        var median = timings[1];
        TestContext.Current.TestOutputHelper?.WriteLine($"daemon start: {string.Join(" / ", timings.Select(t => $"{t:0} ms"))}");
        Assert.True(median <= StartBudget.TotalMilliseconds, $"daemon start took {median:0} ms (median of 3)");

        // Idle RAM after typical use: tree, properties and a desktop-wide selector, then a few quiet seconds.
        var (_, client) = await StartAndConnectAsync(ct);
        await using (client)
        {
            var roots = await client.TreeRootsAsync(cancellationToken: ct);
            await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = roots.Nodes[0].ElementId }, ct);
            await client.SelectorValidateAsync(new SelectorValidateParams { Text = ">> button", MaxResults = 50 }, ct);
        }

        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        using var daemon = Process.GetProcessById(DaemonPid());
        daemon.Refresh();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"daemon idle: working set {daemon.WorkingSet64 / 1048576.0:0.0} MB, private {daemon.PrivateMemorySize64 / 1048576.0:0.0} MB");
        Assert.True(daemon.WorkingSet64 < IdleRamBudget, $"working set {daemon.WorkingSet64 / 1048576.0:0.0} MB");
    }

    public void Dispose() => CliDesktopTests.Uix("stop");

    /// <summary>
    /// S8 regression: a stopped daemon once stayed in the process list with one thread spinning in the DLL detach phase
    /// (exit code already set). Gone means gone from the process list, not just "has an exit code".
    /// </summary>
    private static async Task AssertProcessGoneAsync(int pid)
    {
        var sw = Stopwatch.StartNew();
        while (Process.GetProcesses().Any(p => p.Id == pid))
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"daemon process {pid} is still in the process list after the stop");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<(TimeSpan Elapsed, UixClient Client)> StartAndConnectAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var process = Process.Start(new ProcessStartInfo(RepoPaths.UixExe, "daemon --background")
        {
            UseShellExecute = true, // no inherited handles, like the client auto-start
            WindowStyle = ProcessWindowStyle.Hidden,
        })!;
        while (true)
        {
            try
            {
                var client = await UixClient.ConnectAsync(
                    new UixClientOptions { ClientName = "nfr", AutoStart = false, ConnectTimeout = TimeSpan.FromMilliseconds(50) }, ct);
                return (sw.Elapsed, client);
            }
            catch (Exception ex) when (ex is DaemonNotRunningException or TimeoutException or IOException)
            {
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), "daemon did not come up");
                await Task.Delay(10, ct);
            }
        }
    }

    private static int DaemonPid()
    {
        var path = Uix.Protocol.ProtocolInfo.DefaultDiscoveryFilePath;
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.GetProperty("pid").GetInt32();
    }
}
