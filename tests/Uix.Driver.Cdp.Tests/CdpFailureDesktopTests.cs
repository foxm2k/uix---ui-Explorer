using System.Diagnostics;
using Uix.Client;
using Uix.Core.Selectors;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>A hung renderer in a background tab next to the Web TestApp (the frozen page is a third site: own renderer).</summary>
public sealed class EdgeFrozenTabFixture : EdgeFixture
{
    public const int FreezeMs = 25_000;

    public override string Window => "window[process=\"msedge.exe\", class=\"Chrome_WidgetWin_1\", name^=\"Uix \"]";

    protected override IReadOnlyList<(string Selector, int Count)> Ready => [(" >> cdp::button[attr.data-testid=\"save\"]", 1)];

    private protected override EdgeLaunch Launch(WebTestServer server) =>
        new([server.Url("index.html"), $"{server.ThirdOrigin}/second.html?freeze={FreezeMs}"], App: false);
}

/// <summary>
/// AK-C3 (SPEC-PHASE3 §12): a closed browser makes its elements <c>ElementStale</c> and unreachable endpoints a
/// <c>PartialResult</c>; a hung renderer is a <c>Timeout</c> for its own page only; the daemon stays usable.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpFailureDesktopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Closed_browser_makes_its_elements_stale_and_the_daemon_stays_usable()
    {
        var fixture = new EdgeAppFixture();
        try
        {
            await fixture.InitializeAsync();
            fixture.RequireEdge();
            await using var client = await fixture.ConnectAsync(Ct);
            var save = Assert.Single((await Validate(client, fixture.Window + " >> cdp::button[attr.data-testid=\"save\"]")).Matches);
            var window = Assert.Single((await Validate(client, fixture.Window)).Matches);
            var document = Assert.Single((await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId, Limit = 500 }, Ct)).Nodes, n => n.Tech == "cdp");

            fixture.Edge!.Kill();

            var stale = await Assert.ThrowsAsync<UixRpcException>(() => client.ElementPropertiesAsync(save.ElementId, Ct));
            Assert.Equal(UixErrorCodes.ElementStale, stale.Code);
            var staleRoot = await Assert.ThrowsAsync<UixRpcException>(() => client.TreeChildrenAsync(new TreeChildrenParams { ElementId = document.ElementId }, Ct));
            Assert.Equal(UixErrorCodes.ElementStale, staleRoot.Code);

            // The configured endpoint is gone: searches over all pages name it as a partial result instead of failing.
            var all = await Validate(client, ">> cdp::button");
            Assert.Equal(0, all.Count);
            Assert.Contains(all.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult && d.Message.Contains("not reachable", StringComparison.Ordinal));

            // The daemon keeps working.
            Assert.NotEmpty((await client.TreeRootsAsync(cancellationToken: Ct)).Nodes);
            Assert.Equal(0, (await Validate(client, fixture.Window)).Count);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Hung_renderer_is_a_timeout_for_its_own_page_only()
    {
        var fixture = new EdgeFrozenTabFixture();
        try
        {
            await fixture.InitializeAsync();
            fixture.RequireEdge();
            await using var client = await fixture.ConnectAsync(Ct);
            await Task.Delay(1500, Ct); // the frozen page blocks its renderer 300 ms after load

            var sw = Stopwatch.StartNew();
            var result = await Validate(client, fixture.Window + " >> cdp::button");
            var first = sw.Elapsed;
            Assert.Contains(result.Matches, m => m.Name == "Speichern");
            Assert.DoesNotContain(result.Matches, m => m.AutomationId == "second-btn");
            Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.PartialResult);
            Assert.True(first < TimeSpan.FromSeconds(6), $"first search took {first}");

            // Known to hang: later searches do not wait for it again.
            sw.Restart();
            var again = await Validate(client, fixture.Window + " >> cdp::button[attr.data-testid=\"save\"]");
            Assert.Equal(1, again.Count);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.5), $"second search took {sw.Elapsed}");

            // The other page's elements stay fully usable.
            var save = again.Matches[0];
            sw.Restart();
            Assert.Contains((await client.ElementPropertiesAsync(save.ElementId, Ct)).Properties, p => p.Name == "attr.data-testid");
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.5), $"properties took {sw.Elapsed}");

            // The hung page itself: a timeout, not a crash.
            var window = Assert.Single((await Validate(client, fixture.Window)).Matches);
            var frozen = Assert.Single((await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId, Limit = 500 }, Ct)).Nodes,
                n => n.Tech == "cdp" && n.Name == "Uix Zweite Seite");
            var timeout = await Assert.ThrowsAsync<UixRpcException>(() => client.TreeChildrenAsync(new TreeChildrenParams { ElementId = frozen.ElementId }, Ct));
            Assert.Equal(UixErrorCodes.Timeout, timeout.Code);
            Assert.NotEmpty((await client.TreeRootsAsync(cancellationToken: Ct)).Nodes);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private static Task<SelectorValidateResult> Validate(UixClient client, string text) =>
        client.SelectorValidateAsync(new SelectorValidateParams { Text = text }, Ct);
}
