using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>AK-C2: CDP rectangles against UIA rectangles of the same elements (Chromium's AutomationId is the HTML id).</summary>
internal static class CdpRectangles
{
    /// <summary>
    /// Elements in the main document, in shadow roots, in the same-origin iframe and in the out-of-process iframe. The
    /// <c>iframe</c> elements themselves are not compared: UIA merges an iframe with its document and reports the content box,
    /// the DOM element's box is the border box.
    /// </summary>
    private static readonly string[] s_ids =
    [
        "title", "email", "agree", "news", "cancel", "impressum", "open-inner", "closed-input", "frame-btn", "frame-input", "oop-btn", "oop-link",
        "scroller",
    ];

    public static async Task AssertMatchUiaAsync(EdgeFixture fixture, CancellationToken cancellationToken, double expectedDevicePixelRatio = 0)
    {
        fixture.RequireEdge();
        await using var client = await fixture.ConnectAsync(cancellationToken);
        var compared = new List<string>();
        var failures = new List<string>();
        foreach (var id in s_ids)
        {
            var cdp = await client.SelectorValidateAsync(new SelectorValidateParams { Text = $"{fixture.Window} >> cdp::*[attr.id=\"{id}\"]" }, cancellationToken);
            var uia = await client.SelectorValidateAsync(new SelectorValidateParams { Text = $"{fixture.Window} >> *[aid=\"{id}\"]" }, cancellationToken);
            if (cdp.Count != 1 || uia.Count != 1 || cdp.Matches[0].IsOffscreen || uia.Matches[0].IsOffscreen || cdp.Matches[0].Rect is null || uia.Matches[0].Rect is null)
            {
                continue;
            }

            var (c, u) = (cdp.Matches[0].Rect!, uia.Matches[0].Rect!);
            var deltas = new[] { c.X - u.X, c.Y - u.Y, c.X + c.Width - (u.X + u.Width), c.Y + c.Height - (u.Y + u.Height) };
            compared.Add(id);
            if (deltas.Any(d => Math.Abs(d) > 2))
            {
                failures.Add($"{id}: cdp {c.X},{c.Y},{c.Width},{c.Height} uia {u.X},{u.Y},{u.Width},{u.Height}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(compared.Count >= 8, $"only {compared.Count} comparable elements: {string.Join(", ", compared)}");
        Assert.Contains("open-inner", compared);
        Assert.Contains("frame-btn", compared);
        Assert.Contains("oop-btn", compared);

        if (expectedDevicePixelRatio > 0)
        {
            var save = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = $"{fixture.Window} >> cdp::button[attr.data-testid=\"save\"]" }, cancellationToken)).Matches);
            var dpr = (await client.ElementPropertiesAsync(save.ElementId, cancellationToken)).Properties.Single(p => p.Name == "DevicePixelRatio").Value;
            Assert.Equal(expectedDevicePixelRatio, double.Parse(dpr!, System.Globalization.CultureInfo.InvariantCulture), 3);
        }
    }
}

/// <summary>AK-C2 at Chromium scale 1.5.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpScaledDesktopTests(EdgeScaledFixture fixture) : IClassFixture<EdgeScaledFixture>
{
    [Fact]
    public Task Rectangles_match_uia_within_two_pixels_at_scale_150() => CdpRectangles.AssertMatchUiaAsync(fixture, TestContext.Current.CancellationToken, 1.5);
}

/// <summary>AK-C2 at browser zoom 125 %.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpZoomedDesktopTests(EdgeZoomedFixture fixture) : IClassFixture<EdgeZoomedFixture>
{
    [Fact]
    public Task Rectangles_match_uia_within_two_pixels_at_zoom_125() => CdpRectangles.AssertMatchUiaAsync(fixture, TestContext.Current.CancellationToken, 1.25);
}

/// <summary>AK-C2 at scale 1.5 and zoom 125 % (devicePixelRatio 1.875).</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CdpScaledZoomedDesktopTests(EdgeScaledZoomedFixture fixture) : IClassFixture<EdgeScaledZoomedFixture>
{
    [Fact]
    public Task Rectangles_match_uia_within_two_pixels_at_scale_150_and_zoom_125() => CdpRectangles.AssertMatchUiaAsync(fixture, TestContext.Current.CancellationToken, 1.875);
}
