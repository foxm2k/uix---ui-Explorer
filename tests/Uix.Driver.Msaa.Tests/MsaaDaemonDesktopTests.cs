using System.Threading.Channels;
using Uix.Client;
using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

/// <summary>
/// AK-M1 through the production router over RPC: the real UIA host, the MSAA driver and the MSAA TestApp. Cross-tech selectors
/// with <c>msaa::</c> (child ids, <c>attr.*</c>, <c>[key]</c>), a unique generator selector for every element, the strict hit test
/// and the picker with <c>tech: "msaa"</c>, <c>alternateTechs</c> without stitching, and releases when the registry evicts.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class MsaaDaemonDesktopTests : IAsyncDisposable
{
    private const string Window = "window[name=\"Uix MSAA TestApp\"]";

    private MsaaTestApp _app = MsaaTestApp.Launch();
    private readonly UiaDriver _uia = new();
    private readonly MsaaDriver _msaa = new();
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.msaa.{Guid.NewGuid():N}";
    private DaemonServer? _server;
    private Task? _run;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<UixClient> StartAsync(int registryCapacity = ElementRegistry.DefaultCapacity)
    {
        var service = new UiaElementService(_uia, new ElementRegistry(registryCapacity), foreign: [new MsaaInspectionDriver(_msaa)]);
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, service);
        _run = _server.RunAsync(CancellationToken.None);
        return await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "msaa-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            _server.RequestShutdown();
            await _run!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        _msaa.Dispose();
        _uia.Dispose();
        _app.Dispose();
    }

    private static async Task<SelectorValidateResult> ValidateAsync(UixClient client, string text, int max = 100) =>
        await client.SelectorValidateAsync(new SelectorValidateParams { Text = text, MaxResults = max }, Ct);

    [Theory]
    [InlineData(" > msaa::push-button[attr.id=\"save\"]", "Speichern")]
    [InlineData(" >> msaa::list-item[childid=\"2\"]", "Rechnung 2024")]
    [InlineData(" >> msaa::*[attr.data-testid]", "Speichern")]
    [InlineData(" >> msaa::*[attr.data-testid=\"save;button\"]", "Speichern")]
    [InlineData(" >> msaa::grouping[name=\"Fuß\"] > push-button", "OK")]
    [InlineData(" >> msaa::heading", "Übersicht")]
    [InlineData(" >> msaa::static-text", "Status: bereit")]
    [InlineData(" > msaa::list[attr.id=\"invoices\"] > list-item:nth(3)", "Rechnung 2025")]
    public async Task Cross_tech_selectors_address_msaa_objects_and_simple_elements(string selector, string name)
    {
        await using var client = await StartAsync();
        var result = await ValidateAsync(client, Window + selector);
        Assert.True(result.Count == 1, $"{selector}: {result.Count} ({string.Join("; ", result.Diagnostics.Select(d => d.Message))})");
        var match = result.Matches[0];
        Assert.Equal(("msaa", name, "msaa", "UixMsaaTestApp"), (match.Tech, match.Name, match.FrameworkId, match.ClassName));
        Assert.Null(match.AutomationId);
    }

    [Fact]
    public async Task Counts_follow_the_msaa_tree()
    {
        await using var client = await StartAsync();
        Assert.Equal(3, (await ValidateAsync(client, Window + " >> msaa::list > list-item")).Count);
        Assert.Equal(2, (await ValidateAsync(client, Window + " >> msaa::push-button[name=\"OK\"]")).Count);
        Assert.Equal(7, (await ValidateAsync(client, Window + " > msaa::*")).Count); // the client object is transparent
        Assert.Equal(12, (await ValidateAsync(client, Window + " >> msaa::*")).Count);
        Assert.Equal(0, (await ValidateAsync(client, Window + " >> msaa::push-button[attr.id=\"nope\"]")).Count);
        Assert.Equal(1, (await ValidateAsync(client, Window + " >> msaa::push-button:right-of(msaa::push-button[name=\"Speichern\"])")).Count);
    }

    /// <summary>AK-M1: the generator is unique for every MSAA element, child ids included, and validates back to the element.</summary>
    [Fact]
    public async Task Generator_is_unique_for_every_element()
    {
        await using var client = await StartAsync();
        var elements = (await ValidateAsync(client, Window + " >> msaa::*")).Matches;
        Assert.Equal(12, elements.Count);
        var failures = new List<string>();
        foreach (var element in elements)
        {
            var generated = await client.SelectorGenerateAsync(element.ElementId, Ct);
            var check = await ValidateAsync(client, generated.Text);
            if (!generated.Unique || check.Count != 1 || check.Matches[0].ElementId != element.ElementId)
            {
                failures.Add($"{element.Role} {element.Name}: {generated.Text} → {check.Count}");
                continue;
            }

            Assert.Equal("uia", generated.Model.Segments[0].Tech);
            Assert.Equal("msaa", generated.Model.Segments[^1].Tech);
            Assert.Equal(1, CountOf(generated.Text, "msaa::")); // the switch is written once
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        var save = Assert.Single(elements, e => e.Name == "Speichern");
        Assert.EndsWith("msaa::push-button[attr.id=\"save\"]", (await client.SelectorGenerateAsync(save.ElementId, Ct)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strict_hit_test_and_ancestors_cross_into_msaa_while_uia_stays_the_default()
    {
        await using var client = await StartAsync();
        var item = Assert.Single((await ValidateAsync(client, Window + " >> msaa::list-item[childid=\"2\"]")).Matches);
        var (x, y) = (item.Rect!.X + (item.Rect.Width / 2), item.Rect.Y + (item.Rect.Height / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != _app.ProcessId)
        {
            Assert.Skip("Another window covers the MSAA TestApp.");
        }

        var msaa = (await client.ElementFromPointAsync(x, y, "msaa", Ct)).Node;
        Assert.Equal(("msaa", "list-item", item.ElementId), (msaa?.Tech, msaa?.Role, msaa?.ElementId));
        var uia = (await client.ElementFromPointAsync(x, y, Ct)).Node; // supplement claim: UIA wins without a tech
        Assert.Equal("uia", uia?.Tech);

        var path = (await client.TreeAncestorsAsync(item.ElementId, cancellationToken: Ct)).Nodes;
        Assert.Equal(["msaa:client", "msaa:list", "msaa:list-item"], path.TakeLast(3).Select(n => $"{n.Tech}:{n.Role}"));
        var window = path[^4];
        Assert.Equal(("uia", "window"), (window.Tech, window.Role));
        Assert.Contains("msaa", window.AlternateTechs!);

        // No stitching: the window's UIA children stay as they are; the MSAA client lists its own children.
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId, Limit = 200 }, Ct);
        Assert.All(children.Nodes, n => Assert.Equal("uia", n.Tech));
        var client2 = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = path[^3].ElementId }, Ct);
        Assert.Equal(7, client2.Total);

        var properties = (await client.ElementPropertiesAsync(item.ElementId, Ct)).Properties.ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal(("2", "list-item"), (properties["ChildId"], properties["Role"]));
    }

    [Fact]
    public async Task Hello_lists_the_msaa_driver()
    {
        await using var client = await StartAsync();
        Assert.Contains("msaa", client.Server.Drivers);
        var status = Assert.Single(client.Server.DriverStatus!, s => s.Tech == "msaa");
        Assert.Equal(DriverState.Ready, status.State);
        Assert.Contains("MSAA ready", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Picker_with_tech_msaa_picks_a_cross_tech_selector()
    {
        await using var client = await StartAsync();
        var item = Assert.Single((await ValidateAsync(client, Window + " >> msaa::list-item[childid=\"3\"]")).Matches);
        var (x, y) = (item.Rect!.X + (item.Rect.Width / 2), item.Rect.Y + (item.Rect.Height / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != _app.ProcessId)
        {
            Assert.Skip("Another window covers the MSAA TestApp.");
        }

        var hovers = Channel.CreateUnbounded<PickerHoverNotification>();
        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerHover += n => hovers.Writer.TryWrite(n);
        client.PickerPicked += n => picked.TrySetResult(n);
        await client.PickerStartAsync("msaa", Ct);

        _platform.Input!.Move(x, y);
        var hover = (await hovers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct)).Node;
        Assert.Equal(("msaa", "Rechnung 2025"), (hover.Tech, hover.Name));
        Assert.Contains(_platform.Shown, s => s.Label.StartsWith("msaa · list-item", StringComparison.Ordinal));

        _platform.Input.Click(x, y);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(("msaa", "Rechnung 2025"), (result.Node.Tech, result.Node.Name));
        Assert.True(result.Unique);
        Assert.Contains(" msaa::", result.Selector, StringComparison.Ordinal);
        Assert.Equal(1, (await ValidateAsync(client, result.Selector!)).Count);
    }

    /// <summary>CLAUDE.md invariant 15: an evicted MSAA element gives its COM reference back on its STA lane.</summary>
    [Fact]
    public async Task Registry_eviction_releases_bound_references_on_their_lane()
    {
        await using var client = await StartAsync(registryCapacity: 4);
        // Speichern and Rechnungen: 2 of capacity 4, both with an IA2 uniqueID (only object identities bind).
        var first = (await ValidateAsync(client, Window + " > msaa::*[attr.id]")).Matches.ToArray();
        Assert.Equal(2, first.Length);
        foreach (var element in first)
        {
            await client.ElementPropertiesAsync(element.ElementId, Ct); // binds the registered handle
        }

        Assert.Equal(2, _msaa.Diagnostics.LiveReferences);

        // Registering 12 more elements evicts the bound ones (capacity 4) and releases their references on the lane.
        await ValidateAsync(client, Window + " >> msaa::*");
        await Wait.UntilAsync(() => _msaa.Diagnostics.LiveReferences == 0, TimeSpan.FromSeconds(5), "released after eviction");
        Assert.Equal(2, _msaa.Diagnostics.Released);
        Assert.Equal(0, _msaa.Diagnostics.WrongThreadReleases);
        await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(first[0].ElementId, Ct)); // ElementStale
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// Review S16: an object inside a child window (own HWND, oleacc's standard proxies) – here the <c>BUTTON</c> "Hilfe" below the
    /// client object – keeps the window chain in its path (client → window object → client of the child window), is found once,
    /// gets a unique selector and is the same element for the strict hit test.
    /// </summary>
    [Fact]
    public async Task Objects_of_child_windows_keep_their_window_chain()
    {
        _app.Dispose();
        _app = MsaaTestApp.Launch("--child-window");
        await using var client = await StartAsync();
        var help = Assert.Single((await ValidateAsync(client, Window + " >> msaa::push-button[name=\"Hilfe\"]")).Matches);
        Assert.Equal(("msaa", "Button"), (help.Tech, help.ClassName));

        var path = (await client.TreeAncestorsAsync(help.ElementId, cancellationToken: Ct)).Nodes;
        Assert.Equal(["uia:window", "msaa:client", "msaa:window", "msaa:push-button"], path.TakeLast(4).Select(n => $"{n.Tech}:{n.Role}"));
        Assert.Equal("Uix MSAA TestApp", path[^3].Name);

        var generated = await client.SelectorGenerateAsync(help.ElementId, Ct);
        Assert.True(generated.Unique, generated.Text);
        Assert.Equal(help.ElementId, Assert.Single((await ValidateAsync(client, generated.Text)).Matches).ElementId);

        var (x, y) = (help.Rect!.X + (help.Rect.Width / 2), help.Rect.Y + (help.Rect.Height / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != _app.ProcessId)
        {
            Assert.Skip("Another window covers the MSAA TestApp.");
        }

        var hit = (await client.ElementFromPointAsync(x, y, "msaa", Ct)).Node;
        Assert.Equal(help.ElementId, hit?.ElementId);
    }
}
