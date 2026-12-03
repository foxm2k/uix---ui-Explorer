using Uix.Client;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// S15 on the real desktop: the Web TestApp in a private Edge (scale 1.0), the production router with UIA and CDP, over RPC.
/// Covers stitching, cross-tech selectors (shadow DOM, frames, OOPIF, <c>attr.*</c>, <c>[key]</c>, accessible names), the
/// generator (AK-C1), rectangles against UIA (AK-C2 at 1.0), properties and the hit test.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpDesktopTests(EdgeAppFixture fixture) : IClassFixture<EdgeAppFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Window => fixture.Window;

    [Fact]
    public async Task The_browser_window_gets_the_page_document_as_stitched_child()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var window = Assert.Single((await Validate(client, Window)).Matches);
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId, Limit = 200 }, Ct);
        var document = Assert.Single(children.Nodes, n => n.Tech == "cdp");
        Assert.Equal(("document", "Uix Web TestApp"), (document.Role, document.Name));
        Assert.Equal(children.Nodes.Count, children.Total);
        Assert.Same(document, children.Nodes[^1]); // after the window's own UIA children

        var control = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = document.ElementId }, Ct);
        Assert.Equal(["html"], control.Nodes.Select(n => n.Role));
        var raw = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = document.ElementId, View = TreeView.Raw }, Ct);
        Assert.Equal(["#doctype", "html"], raw.Nodes.Select(n => n.Role));
        var html = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = control.Nodes[0].ElementId }, Ct);
        Assert.Equal(["body"], html.Nodes.Select(n => n.Role)); // head is not in the control view

        // The attach point names the claiming driver ("Inspect with …"); set when registered via tree or path.
        var path = (await client.TreeAncestorsAsync(document.ElementId, cancellationToken: Ct)).Nodes;
        Assert.Equal((window.ElementId, "cdp"), (path[^2].ElementId, Assert.Single(path[^2].AlternateTechs!)));
    }

    [Fact]
    public async Task Paths_run_from_the_desktop_through_the_window_into_shadow_roots_and_frames()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var inner = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.data-testid=\"closed-inner\"]")).Matches);
        var path = (await client.TreeAncestorsAsync(inner.ElementId, cancellationToken: Ct)).Nodes;
        Assert.Equal("uia:pane", $"{path[0].Tech}:{path[0].Role}");
        Assert.Equal("uia:window", $"{path[1].Tech}:{path[1].Role}");
        Assert.Equal(["cdp:document", "cdp:html", "cdp:body", "cdp:div", "cdp:div", "cdp:shadow-root", "cdp:button"], path.Skip(2).Select(n => $"{n.Tech}:{n.Role}"));

        var oop = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.id=\"oop-btn\"]")).Matches);
        var oopPath = (await client.TreeAncestorsAsync(oop.ElementId, cancellationToken: Ct)).Nodes.Select(n => n.Role).ToArray();
        Assert.Equal(["iframe", "document", "html", "body", "button"], oopPath[^5..]);
    }

    [Theory]
    [InlineData(" >> cdp::button[attr.data-testid=\"save\"]", 1)]
    [InlineData(" >> cdp::button[attr.DATA-TESTID=\"save\"]", 1)] // attribute names are case-insensitive
    [InlineData(" > cdp::html", 1)]
    [InlineData(" > cdp::body", 0)] // '>' reaches only the entry root's children
    [InlineData(" >> cdp::input[attr.type=\"checkbox\", attr.disabled]", 1)]
    [InlineData(" >> cdp::input[attr.type=\"checkbox\"]", 2)]
    [InlineData(" >> cdp::button[attr.id=\"open-inner\"]", 1)] // open shadow root
    [InlineData(" >> cdp::button[attr.data-testid=\"closed-inner\"]", 1)] // closed shadow root
    [InlineData(" >> cdp::shadow-root", 2)] // user-agent shadow roots (inside <input>) are left out
    [InlineData(" >> cdp::my-widget >> button", 2)] // '>>' goes through the shadow root
    [InlineData(" >> cdp::button[attr.id=\"frame-btn\"]", 1)] // same-origin iframe
    [InlineData(" >> cdp::button[attr.id=\"oop-btn\"]", 1)] // cross-site out-of-process iframe
    [InlineData(" >> cdp::iframe[attr.id=\"oop-frame\"] >> a", 1)]
    [InlineData(" >> cdp::button[name=\"Speichern\"]", 1)] // accessible name, read on demand
    [InlineData(" >> cdp::*[axrole=\"checkbox\"]", 2)]
    [InlineData(" >> cdp::button[text=\"Abbrechen\"]", 1)]
    [InlineData(" >> cdp::button[attr.id=\"dup\"]", 2)]
    [InlineData(" >> cdp::section >> button[text=\"Übernehmen\"]:nth(1)", 2)]
    [InlineData(" >> cdp::input:right-of(label[attr.for=\"email\"])", 3)] // all inputs in the row, nearest first
    [InlineData(" >> cdp::input:right-of(label[attr.for=\"email\"]):nth(1)", 1)]
    [InlineData(" >> cdp::*[frame$=\"/oopif.html\", attr.id]", 2)]
    [InlineData(" >> cdp::head", 0)] // not in the control view
    public async Task Cross_tech_selectors_find_the_expected_elements(string selector, int expected)
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var result = await Validate(client, Window + selector);
        Assert.True(expected == result.Count, $"{selector}: {result.Count} ({string.Join(", ", result.Matches.Select(m => m.AutomationId ?? m.Name))}) {string.Join("; ", result.Diagnostics.Select(d => d.Code + " " + d.Message))}");
        Assert.All(result.Matches, m => Assert.Equal(("cdp", "dom"), (m.Tech, m.FrameworkId)));
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task Spatial_anchor_finds_the_input_right_of_its_label()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var inputs = (await Validate(client, Window + " >> cdp::input:right-of(label[attr.for=\"email\"])")).Matches;
        Assert.Equal(["email", "agree", "news"], inputs.Select(i => i.AutomationId)); // sorted by distance

        var nearest = Assert.Single((await Validate(client, Window + " >> cdp::input:right-of(label[attr.for=\"email\"]):nth(1)")).Matches);
        Assert.Equal("email", nearest.AutomationId);
    }

    [Fact]
    public async Task Offscreen_state_follows_layout_viewport_and_scroll_containers()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var hidden = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.id=\"hidden-btn\"]")).Matches);
        Assert.True(hidden.IsOffscreen);
        Assert.Null(hidden.Rect); // display: none has no box

        var below = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.id=\"below\"]")).Matches);
        Assert.True(below.IsOffscreen);
        Assert.NotNull(below.Rect);

        var scrolledAway = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.id=\"scroll-btn\"]")).Matches);
        Assert.True(scrolledAway.IsOffscreen);

        var save = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.data-testid=\"save\"]")).Matches);
        Assert.False(save.IsOffscreen);
    }

    /// <summary>AK-C1: the generator is unique for every element with <c>data-testid</c> or <c>id</c>, also in shadow DOM and frames.</summary>
    [Fact]
    public async Task Generator_is_unique_for_every_element_with_testid_or_id()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var elements = (await Validate(client, Window + " >> cdp::*[attr.id]", 500)).Matches
            .Concat((await Validate(client, Window + " >> cdp::*[attr.data-testid]", 500)).Matches)
            .DistinctBy(m => m.ElementId)
            .ToArray();
        Assert.True(elements.Length >= 30, $"only {elements.Length} elements");
        Assert.Contains(elements, e => e.AutomationId == "open-inner");
        Assert.Contains(elements, e => e.AutomationId == "frame-btn");
        Assert.Contains(elements, e => e.AutomationId == "oop-btn");
        Assert.Contains(elements, e => e.Name == "Zu"); // closed shadow root, data-testid only

        var failures = new List<string>();
        foreach (var element in elements)
        {
            var generated = await client.SelectorGenerateAsync(element.ElementId, Ct);
            var check = await Validate(client, generated.Text);
            if (!generated.Unique || check.Count != 1 || check.Matches[0].ElementId != element.ElementId)
            {
                failures.Add($"{element.Role} {element.AutomationId ?? element.Name}: {generated.Text} → {check.Count}");
            }
            else if (generated.Text.Contains(":r1:", StringComparison.Ordinal))
            {
                failures.Add($"volatile id used: {generated.Text}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Generator_writes_the_tech_switch_once_and_prefers_the_test_id()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var save = Assert.Single((await Validate(client, Window + " >> cdp::button[name=\"Speichern\"]")).Matches);
        var generated = await client.SelectorGenerateAsync(save.ElementId, Ct);
        Assert.EndsWith(" >> cdp::button[attr.data-testid=\"save\"]", generated.Text, StringComparison.Ordinal);
        Assert.StartsWith("window[", generated.Text, StringComparison.Ordinal);
        Assert.Equal("uia", generated.Model.Segments[0].Tech);
        Assert.Equal("cdp", generated.Model.Segments[^1].Tech);
        Assert.Contains(generated.Model.Segments[^1].Attributes, a => a.Key == "attr.data-testid");
    }

    /// <summary>
    /// S18 (SPEC-PHASE3 §5.2): <c>selector.generate</c> for a UIA element in Chromium content keeps the UIA selector and adds the
    /// CDP selector of the same DOM element as the first alternative.
    /// </summary>
    [Fact]
    public async Task Generator_offers_the_cdp_selector_as_alternative_for_a_uia_web_element()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var save = Assert.Single((await Validate(client, Window + " >> button[name=\"Speichern\"]")).Matches);
        Assert.Equal("uia", save.Tech);
        var (x, y) = (save.Rect!.X + (save.Rect.Width / 2), save.Rect.Y + (save.Rect.Height / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != fixture.Edge!.ProcessId)
        {
            Assert.Skip("Another window covers the Edge window.");
        }

        var generated = await client.SelectorGenerateAsync(save.ElementId, Ct);
        Assert.DoesNotContain("cdp::", generated.Text, StringComparison.Ordinal); // the UIA selector stays the selector
        Assert.Equal("uia", generated.Model.Segments[^1].Tech);
        var web = generated.Alternatives.FirstOrDefault();
        Assert.True(web is not null && web.EndsWith(" >> cdp::button[attr.data-testid=\"save\"]", StringComparison.Ordinal),
            $"first alternative should be the CDP selector, got: {string.Join(" | ", generated.Alternatives)}");
        Assert.True(generated.Alternatives.Count <= 3);
        var check = await Validate(client, web!);
        Assert.Equal(1, check.Count);
        Assert.Equal("cdp", check.Matches[0].Tech);
    }

    /// <summary>AK-C2 at scale 1.0: CDP rectangles match UIA (same element by AutomationId = HTML id) within 2 px.</summary>
    [Fact]
    public async Task Rectangles_match_uia_within_two_pixels() => await CdpRectangles.AssertMatchUiaAsync(fixture, Ct);

    [Fact]
    public async Task Properties_list_attributes_and_accessible_values()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var save = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.data-testid=\"save\"]")).Matches);
        var properties = (await client.ElementPropertiesAsync(save.ElementId, Ct)).Properties.ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("button", properties["Role"]);
        Assert.Equal("Speichern", properties["Name (accessible)"]);
        Assert.Equal("button", properties["AxRole"]);
        Assert.Equal("save", properties["attr.data-testid"]);
        Assert.Equal("button", properties["attr.type"]);
        Assert.EndsWith("/index.html", properties["Frame"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strict_hit_test_returns_the_cdp_element_and_uia_stays_the_default()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var save = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.data-testid=\"save\"]")).Matches);
        var (x, y) = (save.Rect!.X + (save.Rect.Width / 2), save.Rect.Y + (save.Rect.Height / 2));
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != fixture.Edge!.ProcessId)
        {
            Assert.Skip("Another window covers the Edge window.");
        }

        var cdp = (await client.ElementFromPointAsync(x, y, "cdp", Ct)).Node;
        Assert.Equal(("cdp", "button", save.ElementId), (cdp?.Tech, cdp?.Role, cdp?.ElementId));
        var uia = (await client.ElementFromPointAsync(x, y, Ct)).Node; // supplement claim: UIA wins without a tech
        Assert.Equal("uia", uia?.Tech);

        var oop = Assert.Single((await Validate(client, Window + " >> cdp::button[attr.id=\"oop-btn\"]")).Matches);
        var inFrame = (await client.ElementFromPointAsync(oop.Rect!.X + 5, oop.Rect.Y + 5, "cdp", Ct)).Node;
        Assert.Equal(oop.ElementId, inFrame?.ElementId); // through the out-of-process iframe
    }

    [Fact]
    public async Task Hello_reports_the_cdp_driver_ready_with_its_endpoint()
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(Ct);
        var hello = client.Server;
        Assert.Contains("cdp", hello.Drivers);
        var status = Assert.Single(hello.DriverStatus!, s => s.Tech == "cdp");
        Assert.Equal(DriverState.Ready, status.State);
        Assert.Contains($"127.0.0.1:{fixture.Edge!.Port}", status.Detail, StringComparison.Ordinal);
    }

    private static Task<SelectorValidateResult> Validate(UixClient client, string text, int max = 100) =>
        client.SelectorValidateAsync(new SelectorValidateParams { Text = text, MaxResults = max }, Ct);
}
