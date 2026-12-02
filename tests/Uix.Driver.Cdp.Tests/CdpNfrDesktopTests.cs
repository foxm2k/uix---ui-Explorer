using System.Diagnostics;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>A page with a list of 500 items (NFR measurements).</summary>
public sealed class EdgeBigListFixture : EdgeFixture
{
    protected override string WindowTitle => "Uix Grosse Liste";

    protected override IReadOnlyList<(string Selector, int Count)> Ready => [(" >> cdp::li", 500)];

    private protected override EdgeLaunch Launch(WebTestServer server) => new([server.Url("big.html")], Width: 1000, Height: 900);
}

/// <summary>SPEC-PHASE3 §13 for CDP: <c>tree.children</c> ≤ 200 ms with 500 children, hit test in the picker p95 ≤ 50 ms.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpNfrDesktopTests(EdgeBigListFixture fixture) : IClassFixture<EdgeBigListFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Children_of_a_list_with_500_items_take_at_most_200_ms()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var list = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> cdp::ul[attr.id=\"big\"]" }, Ct)).Matches);
        var durations = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct); // each call takes a new snapshot
            var sw = Stopwatch.StartNew();
            var page = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = list.ElementId, Limit = 50 }, Ct);
            durations.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(500, page.Total);
        }

        var median = durations.Order().ElementAt(durations.Count / 2);
        TestContext.Current.TestOutputHelper?.WriteLine($"tree.children: {string.Join(", ", durations.Select(d => $"{d:0} ms"))}");
        Assert.True(median <= 200, $"median {median:0} ms ({string.Join(", ", durations.Select(d => $"{d:0}"))})");
    }

    [Fact]
    public async Task Picker_hit_tests_with_cdp_preference_have_p95_of_at_most_50_ms()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var items = (await client.SelectorValidateAsync(new SelectorValidateParams { Text = fixture.Window + " >> cdp::li", MaxResults = 500 }, Ct)).Matches
            .Where(i => !i.IsOffscreen && i.Rect is not null).Take(60).ToArray();
        Assert.True(items.Length >= 40, $"only {items.Length} visible items");
        var first = items[0].Rect!;
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(first.X + 3, first.Y + 3).Root != fixture.Edge!.ProcessId)
        {
            Assert.Skip("Another window covers the Edge window.");
        }

        var durations = new List<double>();
        foreach (var item in items)
        {
            var sw = Stopwatch.StartNew();
            var hit = await fixture.Service.FromPointAsync(item.Rect!.X + 3, item.Rect.Y + 3, "cdp", strict: false, Ct);
            durations.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(("cdp", "li"), (hit?.Node.Tech, hit?.Node.Role));
            await Task.Delay(16, Ct); // ~60 Hz like the picker
        }

        var p95 = durations.Order().ElementAt((int)Math.Ceiling(durations.Count * 0.95) - 1);
        TestContext.Current.TestOutputHelper?.WriteLine($"hit test p95 {p95:0.0} ms, max {durations.Max():0.0} ms");
        Assert.True(p95 <= 50, $"p95 {p95:0.0} ms");
    }
}
