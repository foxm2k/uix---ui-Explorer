using Uix.Client;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// Two tabs in one browser window (SPEC-PHASE3 §6 "Ziele ↔ Fenster"): both pages are entry roots of the window; the background
/// tab is <c>isOffscreen</c> without rectangles, its elements stay addressable.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpTabsDesktopTests(EdgeTabsFixture fixture) : IClassFixture<EdgeTabsFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Both_tabs_are_entry_roots_of_the_window_and_the_background_tab_is_offscreen()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var window = Assert.Single((await Validate(client, fixture.Window)).Matches);
        var documents = (await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId, Limit = 500 }, Ct)).Nodes
            .Where(n => n.Tech == "cdp").ToArray();
        Assert.Equal(2, documents.Length);
        Assert.Equal(["Uix Web TestApp", "Uix Zweite Seite"], documents.Select(d => d.Name).Order());
        var visible = Assert.Single(documents, d => !d.IsOffscreen);
        var hidden = Assert.Single(documents, d => d.IsOffscreen);
        Assert.NotNull(visible.Rect);
        Assert.Null(hidden.Rect);

        // Elements of the background tab are found, offscreen and without a rectangle; the visible tab's are on screen.
        var (hiddenButton, visibleButton) = hidden.Name == "Uix Zweite Seite"
            ? ("cdp::button[attr.id=\"second-btn\"]", "cdp::button[attr.id=\"cancel\"]")
            : ("cdp::button[attr.id=\"cancel\"]", "cdp::button[attr.id=\"second-btn\"]");
        var inBackground = Assert.Single((await Validate(client, fixture.Window + " >> " + hiddenButton)).Matches);
        Assert.True(inBackground.IsOffscreen);
        Assert.Null(inBackground.Rect);
        var inFront = Assert.Single((await Validate(client, fixture.Window + " >> " + visibleButton)).Matches);
        Assert.False(inFront.IsOffscreen);
        Assert.NotNull(inFront.Rect);
    }

    [Fact]
    public async Task Generator_is_unique_in_both_tabs()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        foreach (var selector in new[] { " >> cdp::button[attr.id=\"second-btn\"]", " >> cdp::button[attr.data-testid=\"save\"]" })
        {
            var element = Assert.Single((await Validate(client, fixture.Window + selector)).Matches);
            var generated = await client.SelectorGenerateAsync(element.ElementId, Ct);
            Assert.True(generated.Unique, generated.Text);
            Assert.Equal(element.ElementId, Assert.Single((await Validate(client, generated.Text)).Matches).ElementId);
        }
    }

    private static Task<SelectorValidateResult> Validate(UixClient client, string text) =>
        client.SelectorValidateAsync(new SelectorValidateParams { Text = text }, Ct);
}
