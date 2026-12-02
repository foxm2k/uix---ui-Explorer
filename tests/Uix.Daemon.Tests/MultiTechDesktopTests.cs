using Uix.Client;
using Uix.Core.Selectors;
using Uix.Daemon.Elements;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// AK-T2 (SPEC-PHASE3 §12): the real UIA host with a deterministic foreign driver attached to a real window – the WinForms
/// TestApp's <c>ForeignHostPanel</c> (its own HWND). Selectors, generator, stitched tree and the picker handoff (fake input,
/// real hit test via <c>WindowFromPoint</c>) run through the production router.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class MultiTechDesktopTests : IAsyncDisposable
{
    private const string Window = "window[aid=\"MainForm\"]";

    private readonly TestAppSession _app = TestAppSession.Launch(TestAppKind.WinForms);
    private readonly UiaDriver _driver = new();
    private readonly long _panel;
    private readonly ScreenRect _bounds;
    private readonly FakeNode _foreignRoot;
    private readonly UiaElementService _service;
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";
    private readonly DaemonServer _server;
    private readonly Task _run;

    public MultiTechDesktopTests()
    {
        _panel = _app.ElementOf("ForeignHostPanel").Properties.NativeWindowHandle.Value;
        _bounds = _app.BoundsOf("ForeignHostPanel");
        var (x, y) = (_bounds.X, _bounds.Y);
        _foreignRoot = new FakeNode("#root").Add(
            new FakeNode("document", ("name", "Panel-Seite")).Hwnd(_panel).At(x, y, _bounds.Width, _bounds.Height).Add(
                new FakeNode("html").At(x, y, _bounds.Width, _bounds.Height).Add(
                    new FakeNode("body").At(x, y, _bounds.Width, _bounds.Height).Add(
                        new FakeNode("button", ("attr.data-testid", "send"), ("name", "Senden")).At(x + 10, y + 10, 80, 30),
                        new FakeNode("button", ("attr.id", "back"), ("name", "Zurück")).At(x + 10, y + 60, 80, 30),
                        new FakeNode("input", ("attr.id", "agree"), ("attr.disabled", "")).At(x + 100, y + 10, 16, 16)))));
        var selector = new FakeForeignDriver(_foreignRoot)
        {
            // Real window ancestry: '>' = attached to the host's own window, '>>' = to it or a window below it.
            AttachedBelow = (host, window, combinator) => combinator == Combinator.Child
                ? host.NativeWindow == window
                : host.NativeWindow != 0 && WindowProbe.WindowAndAncestors((nint)window).Contains((nint)host.NativeWindow),
        };
        var foreign = new FakeInspectionDriver(selector, _foreignRoot)
        {
            Claim = w => w.Handle == _panel ? new WindowClaim(ClaimLevel.Primary, Stitch: true) : WindowClaim.None,
        };
        _service = new UiaElementService(_driver, new ElementRegistry(), foreign: [foreign]);
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, _service);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(5));
        _driver.Dispose();
        _app.Dispose();
    }

    private Task<UixClient> ConnectAsync() => UixClient.ConnectAsync(
        new UixClientOptions { ClientName = "multitech-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);

    private async Task<SelectorValidateResult> ValidateAsync(UixClient client, string text) =>
        await client.SelectorValidateAsync(new SelectorValidateParams { Text = text }, Ct);

    [Fact]
    public async Task The_real_panel_gets_the_foreign_content_as_children_and_paths_run_through_it()
    {
        await using var client = await ConnectAsync();
        var panel = Assert.Single((await ValidateAsync(client, Window + " >> pane[aid=\"ForeignHostPanel\"]")).Matches);

        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = panel.ElementId }, Ct);
        var document = Assert.Single(children.Nodes);
        Assert.Equal(("fake", "document", "Panel-Seite"), (document.Tech, document.Role, document.Name));

        var send = Assert.Single((await ValidateAsync(client, Window + " >> fake::button[attr.data-testid=\"send\"]")).Matches);
        var path = (await client.TreeAncestorsAsync(send.ElementId, cancellationToken: Ct)).Nodes;
        Assert.Equal(["uia:pane", "uia:window", "uia:pane", "fake:document", "fake:html", "fake:body", "fake:button"], path.Select(n => $"{n.Tech}:{n.Role}"));
        Assert.Equal(panel.ElementId, path[2].ElementId);
        Assert.Equal(["fake"], path[2].AlternateTechs);
    }

    [Fact]
    public async Task Selectors_cross_into_the_foreign_content_by_real_window_ancestry()
    {
        await using var client = await ConnectAsync();
        Assert.Equal(1, (await ValidateAsync(client, Window + " >> fake::button[attr.data-testid=\"send\"]")).Count);
        Assert.Equal(0, (await ValidateAsync(client, Window + " > fake::html")).Count); // the content is attached to the panel, not the window
        Assert.Equal(2, (await ValidateAsync(client, Window + " >> pane[aid=\"ForeignHostPanel\"] > fake::html >> button")).Count);
        Assert.Equal("agree", Assert.Single((await ValidateAsync(client, Window + " >> fake::input[attr.disabled]")).Matches).AutomationId);
        Assert.Equal("back", Assert.Single((await ValidateAsync(client, Window + " >> fake::button:below(button[name=\"Senden\"])")).Matches).AutomationId);

        var other = await ValidateAsync(client, Window + " >> list[aid=\"ItemsListBox\"] >> fake::button"); // a host without foreign content
        Assert.Contains(other.Diagnostics, d => d.Code == DiagnosticCodes.NoForeignContent);
    }

    [Fact]
    public async Task Generator_builds_a_unique_cross_tech_selector()
    {
        await using var client = await ConnectAsync();
        var back = Assert.Single((await ValidateAsync(client, Window + " >> fake::button[name=\"Zurück\"]")).Matches);
        var generated = await client.SelectorGenerateAsync(back.ElementId, Ct);
        Assert.Equal("window[aid=\"MainForm\", process=\"Uix.TestApp.WinForms.exe\"] >> fake::button[attr.id=\"back\"]", generated.Text);
        Assert.True(generated.Unique);
        Assert.Equal("uia", generated.Model.Segments[0].Tech);
        Assert.Equal("fake", generated.Model.Segments[^1].Tech);
    }

    /// <summary>AK-T1 on the real desktop: selectors without a prefix are untouched by a registered foreign driver.</summary>
    [Theory]
    [InlineData(Window + " >> button")]
    [InlineData(Window + " > *")]
    [InlineData(Window + " >> pane")]
    [InlineData(Window + " >> list >> listitem[name^=\"Rechnung\"]:nth(2)")]
    public async Task Selectors_without_prefix_match_like_uia_alone(string text)
    {
        var plain = new UiaElementService(_driver, new ElementRegistry());
        var expected = await SelectorMatcher.MatchAsync(SelectorParser.Parse(text).Ast!, plain.Drivers, cancellationToken: Ct);
        var actual = await SelectorMatcher.MatchAsync(SelectorParser.Parse(text).Ast!, _service.Drivers, cancellationToken: Ct);
        Assert.NotEmpty(actual.Matches);
        Assert.Equal(expected.Matches.Select(m => m.Identity), actual.Matches.Select(m => m.Identity));
        Assert.All(actual.Matches, m => Assert.Equal("uia", m.Tech));
    }

    [Fact]
    public async Task Picker_hands_over_to_the_primary_driver_and_picks_a_cross_tech_selector()
    {
        await using var client = await ConnectAsync();
        var hovers = System.Threading.Channels.Channel.CreateUnbounded<PickerHoverNotification>();
        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerHover += n => hovers.Writer.TryWrite(n);
        client.PickerPicked += n => picked.TrySetResult(n);
        await client.PickerStartAsync(Ct);

        var ok = _app.BoundsOf("OkButton");
        _platform.Input!.Move(ok.Center.X, ok.Center.Y);
        Assert.Equal(("uia", "OkButton"), await NextHoverAsync());

        _platform.Input.Move(_bounds.X + 50, _bounds.Y + 25);
        Assert.Equal(("fake", "Senden"), await NextHoverAsync());
        Assert.Contains(_platform.Shown, s => s.Label.StartsWith("fake · button", StringComparison.Ordinal));

        _platform.Input.Click(_bounds.X + 50, _bounds.Y + 25);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(("fake", "Senden"), (result.Node.Tech, result.Node.Name));
        Assert.Equal("window[aid=\"MainForm\", process=\"Uix.TestApp.WinForms.exe\"] >> fake::button[attr.data-testid=\"send\"]", result.Selector);
        Assert.True(result.Unique);
        Assert.Equal("fake:button", $"{result.Ancestors[^1].Tech}:{result.Ancestors[^1].Role}");

        async Task<(string, string?)> NextHoverAsync()
        {
            var n = (await hovers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct)).Node;
            return (n.Tech, n.Tech == "uia" ? n.AutomationId : n.Name);
        }
    }
}
