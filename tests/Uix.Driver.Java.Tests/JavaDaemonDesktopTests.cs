using System.Diagnostics;
using System.Threading.Channels;
using Uix.Client;
using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Java.Tests;

/// <summary>
/// AK-J1 and the hang isolation through the production router over RPC: the real UIA host, the Java driver with the real
/// <c>WindowsAccessBridge-64.dll</c> and the Swing TestApp (Access Bridge enabled for its JVM only). Skips without a JDK.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class JavaDaemonDesktopTests : IAsyncDisposable
{
    private readonly UiaDriver _uia = new();
    private readonly JavaDriver _java = new();
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.java.{Guid.NewGuid():N}";
    private readonly List<IDisposable> _apps = [];
    private DaemonServer? _server;
    private Task? _run;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SwingTestApp Launch(int x = 140, int y = 520, double? uiScale = null, bool bridge = true)
    {
        var app = SwingTestApp.Launch(x: x, y: y, uiScale: uiScale, bridge: bridge);
        _apps.Add(app);
        return app;
    }

    private async Task<UixClient> StartAsync()
    {
        var service = new UiaElementService(_uia, new ElementRegistry(), foreign: [new JavaInspectionDriver(_java)]);
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, service);
        _run = _server.RunAsync(CancellationToken.None);
        return await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "java-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            _server.RequestShutdown();
            await _run!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        _java.Dispose();
        _uia.Dispose();
        foreach (var app in _apps)
        {
            app.Dispose();
        }
    }

    private static async Task<SelectorValidateResult> ValidateAsync(UixClient client, string text, int max = 100) =>
        await client.SelectorValidateAsync(new SelectorValidateParams { Text = text, MaxResults = max }, Ct);

    private static (int X, int Y) Center(NodeSummary node) => (node.Rect!.X + (node.Rect.Width / 2), node.Rect.Y + (node.Rect.Height / 2));

    [Theory]
    [InlineData(" >> java::push-button[name=\"Tief\"]", "Tief", "push-button")]
    [InlineData(" >> java::panel[name=\"Lieferant\"] > push-button[name=\"Speichern\"]", "Speichern", "push-button")]
    [InlineData(" >> java::text[name=\"Firma:\"]", "Firma:", "text")]
    [InlineData(" >> java::text[vname=\"Ort:\"]", "Ort:", "text")]
    [InlineData(" >> java::check-box[name=\"Newsletter\"]", "Newsletter", "check-box")]
    [InlineData(" >> java::combo-box[name=\"Land\"]", "Land", "combo-box")]
    [InlineData(" >> java::radio-button[name=\"Express\"]", "Express", "radio-button")]
    [InlineData(" >> java::page-tab[name=\"Erweitert\"]", "Erweitert", "page-tab")]
    [InlineData(" > java::root-pane >> panel[name=\"Innen\"] > push-button", "Tief", "push-button")]
    [InlineData(" >> java::list[name=\"Rechnungen\"] > label[name=\"Rechnung 2024\"]", "Rechnung 2024", "label")]
    [InlineData(" >> java::push-button[name=\"OK\"]:right-of(push-button[name=\"Entfernbar\"])", "OK", "push-button")]
    public async Task Cross_tech_selectors_address_swing_controls(string selector, string name, string role)
    {
        var app = Launch();
        await using var client = await StartAsync();
        var result = await ValidateAsync(client, app.Selector + selector);
        Assert.True(result.Count == 1, $"{selector}: {result.Count} ({string.Join("; ", result.Diagnostics.Select(d => d.Message))})");
        var match = result.Matches[0];
        Assert.Equal(("java", name, role, "java"), (match.Tech, match.Name, match.Role, match.FrameworkId));
        Assert.Null(match.AutomationId);
        Assert.Null(match.ClassName);
        Assert.Equal(app.ProcessId, match.Pid);
    }

    [Fact]
    public async Task Duplicate_names_count_once_per_component_and_hidden_tabs_are_offscreen()
    {
        var app = Launch();
        await using var client = await StartAsync();
        Assert.Equal(2, (await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Speichern\"]")).Count);
        var details = Assert.Single((await ValidateAsync(client, app.Selector + " >> java::toggle-button[name=\"Details\"]")).Matches);
        Assert.True(details.IsOffscreen);
        Assert.Null(details.Rect);
    }

    /// <summary>AK-J1: the generator is unique for every named Java element (100 %), and the selector finds exactly that element.</summary>
    [Fact]
    public async Task Generator_is_unique_for_every_named_element()
    {
        var app = Launch();
        await using var client = await StartAsync();
        var all = await ValidateAsync(client, app.Selector + " >> java::*", max: 500);
        var named = all.Matches.Where(m => !string.IsNullOrEmpty(m.Name)).ToArray();
        Assert.True(named.Length >= 25, $"only {named.Length} named elements");
        var failures = new List<string>();
        foreach (var element in named)
        {
            var generated = await client.SelectorGenerateAsync(element.ElementId, Ct);
            var check = await ValidateAsync(client, generated.Text);
            if (!generated.Unique || check.Count != 1 || check.Matches[0].ElementId != element.ElementId)
            {
                failures.Add($"{element.Role} '{element.Name}' ({element.ElementId}): {generated.Text} → {check.Count} (unique: {generated.Unique})");
            }
            else
            {
                Assert.Contains(" java::", generated.Text, StringComparison.Ordinal);
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>AK-J1: rectangles within 2 px of what Swing itself computes in device pixels, at uiScale 1.0 and 1.5.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public async Task Rectangles_match_swing_within_two_pixels(double uiScale)
    {
        var app = Launch(x: 140, y: 380, uiScale: uiScale);
        await using var client = await StartAsync();
        var reported = app.Bounds().Where(b => b.Name != app.Title).ToArray(); // the frame is an entry root: transparent in selectors
        Assert.True(reported.Length >= 20, $"only {reported.Length} reported components");
        var matches = (await ValidateAsync(client, app.Selector + " >> java::*", max: 500)).Matches.Where(m => m.Rect is not null).ToArray();
        var window = WindowProbe.WindowRect((nint)app.Window)!.Value;
        var failures = new List<string>();
        foreach (var (name, rect) in reported)
        {
            var candidates = matches.Where(m => m.Name == name).Select(m => m.Rect!).ToArray();
            if (!candidates.Any(r => Math.Abs(r.X - rect.X) <= 2 && Math.Abs(r.Y - rect.Y) <= 2 &&
                    Math.Abs(r.X + r.Width - rect.X - rect.Width) <= 2 && Math.Abs(r.Y + r.Height - rect.Y - rect.Height) <= 2))
            {
                failures.Add($"'{name}': swing {rect} vs uix [{string.Join(", ", candidates.Select(r => $"{r.X},{r.Y} {r.Width}x{r.Height}"))}]");
            }
        }

        Assert.True(failures.Count == 0, $"window {window}, uiScale {uiScale}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");

        // The frame (entry root, in the tree below the window) covers the window rectangle.
        var windowId = Assert.Single((await ValidateAsync(client, app.Selector)).Matches).ElementId;
        var frame = Assert.Single((await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = windowId }, Ct)).Nodes, n => n.Tech == "java");
        Assert.True(Math.Abs(frame.Rect!.X - window.X) <= 2 && Math.Abs(frame.Rect.Y - window.Y) <= 2 &&
            Math.Abs(frame.Rect.Width - window.Width) <= 2 && Math.Abs(frame.Rect.Height - window.Height) <= 2, $"frame {frame.Rect} vs window {window}");
    }

    [Fact]
    public async Task Java_root_hangs_below_the_window_and_hit_tests_without_tech_return_java()
    {
        var app = Launch();
        await using var client = await StartAsync();
        var window = Assert.Single((await ValidateAsync(client, app.Selector)).Matches);
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId }, Ct);
        Assert.Equal(("java", "frame"), (children.Nodes[^1].Tech, children.Nodes[^1].Role)); // UIA children first, then the entry root
        Assert.Equal(app.Title, children.Nodes[^1].Name);

        var tief = Assert.Single((await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Tief\"]")).Matches);
        var (x, y) = Center(tief);
        if (WindowProbe.ProcessIdsAt(x, y).Root != app.ProcessId)
        {
            Assert.Skip("Another window covers the Swing TestApp.");
        }

        var hit = (await client.ElementFromPointAsync(x, y, Ct)).Node;
        Assert.Equal(("java", "Tief", tief.ElementId), (hit.Tech, hit.Name, hit.ElementId));
        var ancestors = await client.TreeAncestorsAsync(tief.ElementId, cancellationToken: Ct);
        Assert.Contains(ancestors.Nodes, n => n.Tech == "uia" && n.ElementId == window.ElementId);
        Assert.Equal("uia", (await client.ElementFromPointAsync(x, y, "uia", Ct)).Node.Tech); // strict tech: UIA's own element
    }

    [Fact]
    public async Task Hit_test_p95_is_at_most_50_ms()
    {
        var app = Launch();
        await using var client = await StartAsync();
        var targets = (await ValidateAsync(client, app.Selector + " >> java::*", max: 500)).Matches
            .Where(m => m.Rect is { Width: > 4, Height: > 4 } && !m.IsOffscreen).Select(Center).ToArray();
        if (targets.Any(t => WindowProbe.ProcessIdsAt(t.X, t.Y).Root != app.ProcessId))
        {
            Assert.Skip("Another window covers the Swing TestApp.");
        }

        await client.ElementFromPointAsync(targets[0].X, targets[0].Y, Ct); // warm-up (claims, calibration)
        var times = new List<double>();
        for (var i = 0; i < 60; i++)
        {
            var (x, y) = targets[i % targets.Length];
            var sw = Stopwatch.StartNew();
            var node = (await client.ElementFromPointAsync(x, y, Ct)).Node;
            times.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal("java", node.Tech);
        }

        times.Sort();
        var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        Assert.True(p95 <= 50, $"hit test p95 {p95:0.0} ms (median {times[times.Count / 2]:0.0} ms)");
    }

    [Fact]
    public async Task Picker_without_tech_returns_java_nodes_and_a_unique_cross_tech_selector()
    {
        var app = Launch();
        await using var client = await StartAsync();
        var tief = Assert.Single((await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Tief\"]")).Matches);
        var (x, y) = Center(tief);
        if (WindowProbe.ProcessIdsAt(x, y).Root != app.ProcessId)
        {
            Assert.Skip("Another window covers the Swing TestApp.");
        }

        var hovers = Channel.CreateUnbounded<PickerHoverNotification>();
        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerHover += n => hovers.Writer.TryWrite(n);
        client.PickerPicked += n => picked.TrySetResult(n);
        await client.PickerStartAsync(cancellationToken: Ct);

        _platform.Input!.Move(x, y);
        var hover = (await hovers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct)).Node;
        Assert.Equal(("java", "Tief"), (hover.Tech, hover.Name));
        Assert.Contains(_platform.Shown, s => s.Label.StartsWith("java · push-button", StringComparison.Ordinal));

        _platform.Input.Click(x, y);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(("java", "Tief", tief.ElementId), (result.Node.Tech, result.Node.Name, result.Node.ElementId));
        Assert.True(result.Unique);
        Assert.Contains(" java::", result.Selector, StringComparison.Ordinal);
        Assert.Equal(tief.ElementId, Assert.Single((await ValidateAsync(client, result.Selector!)).Matches).ElementId);
    }

    [Fact]
    public async Task Removed_component_is_stale_and_status_reports_the_running_bridge()
    {
        var app = Launch();
        await using var client = await StartAsync();
        var removable = Assert.Single((await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Entfernbar\"]")).Matches);
        Assert.Contains(await client.ElementPropertiesAsync(removable.ElementId, Ct) is var p ? p.Properties : [], q => q.Name == "Name" && q.Value == "Entfernbar");
        app.Remove("Entfernbar");
        var error = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(removable.ElementId, Ct));
        Assert.Equal(UixErrorCodes.ElementStale, error.Code);
        Assert.Equal(0, (await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Entfernbar\"]")).Count);

        var status = Assert.Single(client.Server.DriverStatus!, s => s.Tech == "java");
        Assert.Equal(DriverState.Ready, status.State);
        Assert.Contains("WindowsAccessBridge-64.dll", status.Detail, StringComparison.Ordinal);
        Assert.Equal(0, _java.Diagnostics.WrongThreadCalls);
    }

    /// <summary>
    /// SPEC-PHASE3 §8/§13: a blocked event dispatch thread makes Java calls fail fast with "busy" after the 1-s budget, while UIA
    /// (WinForms TestApp) answers as usual; Java recovers once the EDT runs again. No reference leaks over the whole run.
    /// </summary>
    [Fact]
    public async Task Frozen_swing_edt_never_blocks_uia_and_java_recovers()
    {
        var app = Launch();
        using var winForms = TestAppSession.Launch(TestAppKind.WinForms);
        await using var client = await StartAsync();
        const string uiaSelector = "window[name=\"Uix TestApp (WinForms)\"] >> button";
        Assert.True((await ValidateAsync(client, uiaSelector)).Count > 0);
        var tief = Assert.Single((await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Tief\"]")).Matches);

        app.Freeze(5000);
        var sw = Stopwatch.StartNew();
        var hung = await ValidateAsync(client, app.Selector + " >> java::push-button");
        var hungMs = sw.ElapsedMilliseconds;
        Assert.Equal(0, hung.Count);
        Assert.Contains(hung.Diagnostics, d => d.Message.Contains("busy", StringComparison.Ordinal));
        Assert.True(hungMs < 3000, $"hung java search took {hungMs} ms");

        // While the EDT is still blocked: Java fails at once, UIA answers normally.
        sw.Restart();
        var busy = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(tief.ElementId, Ct));
        Assert.Equal(UixErrorCodes.Timeout, busy.Code);
        Assert.Contains("busy", busy.Message, StringComparison.Ordinal);
        Assert.True(sw.ElapsedMilliseconds < 500, $"busy java call took {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        Assert.True((await ValidateAsync(client, uiaSelector)).Count > 0);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"UIA while java hangs took {sw.ElapsedMilliseconds} ms");

        app.WaitThawed(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => _java.Bridge?.Busy is null, TimeSpan.FromSeconds(5), "bridge recovered");
        Assert.Equal(1, (await ValidateAsync(client, app.Selector + " >> java::push-button[name=\"Tief\"]")).Count);
        Assert.Contains((await client.ElementPropertiesAsync(tief.ElementId, Ct)).Properties, q => q.Name == "Name" && q.Value == "Tief");
        Assert.True(_java.Diagnostics.BusyEvents >= 1);

        _server!.RequestShutdown();
        await _run!.WaitAsync(TimeSpan.FromSeconds(5));
        _server = null;
        _java.Dispose();
        Assert.Equal(0, _java.Diagnostics.LiveReferences);
        Assert.Equal(0, _java.Diagnostics.WrongThreadCalls);
    }

    /// <summary>AK-J2: a JVM without the Access Bridge stays a UIA window, with a clear diagnosis in driverStatus.</summary>
    [Fact]
    public async Task Jvm_without_the_bridge_falls_back_to_uia_with_a_diagnosis()
    {
        if (SwingTestApp.BridgeEnabledForAllJvms)
        {
            Assert.Skip("The Access Bridge is enabled for all JVMs of this user (jabswitch): every JVM loads it.");
        }

        var app = Launch(bridge: false);
        await using var client = await StartAsync();
        var window = Assert.Single((await ValidateAsync(client, app.Selector)).Matches);
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId }, Ct);
        Assert.DoesNotContain(children.Nodes, n => n.Tech == "java");
        var result = await ValidateAsync(client, app.Selector + " >> java::*");
        Assert.Equal(0, result.Count);

        var detail = _java.StatusDetail;
        Assert.Contains($"(pid {app.ProcessId}): the Access Bridge is not enabled in this JVM", detail, StringComparison.Ordinal);
        Assert.Contains("jabswitch -enable", detail, StringComparison.Ordinal);
        Assert.Equal(DriverState.Ready, Assert.Single(client.Server.DriverStatus!, s => s.Tech == "java").State); // the daemon stays usable
        Assert.True((await ValidateAsync(client, app.Selector)).Count == 1);
    }
}
