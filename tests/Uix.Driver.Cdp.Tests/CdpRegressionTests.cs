using System.Net;
using System.Text;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Cdp.Tests.Fakes;
using static Uix.Driver.Cdp.Tests.Fakes.FakeDom;

namespace Uix.Driver.Cdp.Tests;

/// <summary>Regression tests for the S15 review findings (deep pages, navigation, shared captures, failure mapping, hygiene).</summary>
public sealed class CdpRegressionTests : IAsyncDisposable
{
    private const string Window = "window[process=\"msedge.exe\"]";

    private readonly FakeWeb _web = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await _web.Driver.DisposeAsync();

    private async Task<MatchResult> MatchAsync(string selector, CancellationToken? cancellationToken = null)
    {
        var parsed = SelectorEngine.Analyze(selector, _web.Drivers);
        Assert.True(parsed.Ok, string.Join("; ", parsed.Diagnostics.Select(d => d.Message)));
        return await SelectorMatcher.MatchAsync(parsed.Ast!, _web.Drivers, cancellationToken: cancellationToken ?? Ct);
    }

    /// <summary>Review 1: <c>DOM.getDocument { depth: -1 }</c> of a page 300 levels deep exceeds the default JSON depth of 64.</summary>
    [Fact]
    public async Task Deep_pages_are_read()
    {
        var body = _web.Page.Document.Children[1].Children[1];
        var current = Element("div", [0, 0, 10, 10]);
        body.Add(current);
        for (var i = 0; i < 300; i++)
        {
            var child = Element("div", [0, 0, 10, 10]);
            current.Add(child);
            current = child;
        }

        current.Add(Element("button", [20, 100, 50, 20], ("id", "deepest")));
        var deepest = (CdpNode)Assert.Single((await MatchAsync(Window + " >> cdp::button[attr.id=\"deepest\"]")).Matches);
        Assert.Equal(306, (await _web.Driver.GetPathAsync(deepest, Ct)).Count); // root, document, html, body, 301 divs, button
    }

    /// <summary>Review 2: after a navigation backend ids start again; an old handle must be stale, not another element.</summary>
    [Fact]
    public async Task Old_handles_are_stale_after_a_navigation_even_if_the_backend_id_is_reused()
    {
        var cancel = (CdpNode)Assert.Single((await MatchAsync(Window + " >> cdp::button[attr.id=\"cancel\"]")).Matches);
        _web.Page.LoaderId = "L2"; // same document numbers, new document instance
        await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct);

        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.DescribeAsync(cancel.Handle, Ct));
        var again = (CdpNode)Assert.Single((await MatchAsync(Window + " >> cdp::button[attr.id=\"cancel\"]")).Matches);
        Assert.NotEqual(cancel.Identity, again.Identity); // a new elementId, never the old one for another element
        Assert.Equal(cancel.Handle.BackendNodeId, again.Handle.BackendNodeId);
    }

    /// <summary>Review 3: a capture shared by several requests must not fail them when the first caller cancels.</summary>
    [Fact]
    public async Task Cancelling_one_caller_does_not_fail_others_that_share_the_capture()
    {
        await MatchAsync(Window + " >> cdp::html"); // pages and sessions known
        await Task.Delay(CdpBrowser.SnapshotLifetime + TimeSpan.FromMilliseconds(50), Ct);
        _web.Page.ResponseDelay = TimeSpan.FromMilliseconds(150);
        using var first = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        var cancelled = MatchAsync(Window + " >> cdp::button", first.Token);
        await Task.Delay(5, Ct);
        var other = MatchAsync(Window + " >> cdp::button");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(8, (await other).Matches.Count);
    }

    /// <summary>Review 5: a browser that is gone yields stale elements, an empty hit test and partial searches – never other errors.</summary>
    [Fact]
    public async Task Closed_browser_errors_are_mapped_everywhere()
    {
        var save = (CdpNode)Assert.Single((await MatchAsync(Window + " >> cdp::button[attr.data-testid=\"save\"]")).Matches);
        var root = (CdpNode)Assert.Single((await _web.Driver.AttachAsync(_web.BrowserWindow, Combinator.Child, Ct)).Candidates);
        _web.Browser.Close();
        await Task.Delay(50, Ct);

        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.GetPathAsync(save.Handle, Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _web.Driver.GetPropertiesAsync(save.Handle, Ct));
        var found = await _web.Driver.FindAsync(root, SelectorParser.Parse("cdp::button").Ast!.Steps[0].Segment, Combinator.Descendant, Ct);
        Assert.Empty(found.Candidates);
        _web.Host.WindowAtPoint = FakeWeb.Widget;
        Assert.Null(await _web.Driver.FromPointAsync(150, 270, Ct));
        Assert.Empty((await MatchAsync(Window + " >> cdp::button")).Matches);
    }

    /// <summary>Review 7: <c>DOM.getDocument</c> switches the DOM agent on; every capture switches it off again.</summary>
    [Fact]
    public async Task Each_capture_switches_the_dom_agent_off_again()
    {
        await MatchAsync(Window + " >> cdp::button");
        var methods = _web.Browser.Methods.ToArray();
        Assert.Equal(methods.Count(m => m == CdpMethods.DomGetDocument), methods.Count(m => m == CdpMethods.DomDisable));
        Assert.Equal(2, methods.Count(m => m == CdpMethods.DomDisable)); // the page and its out-of-process iframe
        Assert.True(Array.LastIndexOf(methods, CdpMethods.DomDisable) > Array.LastIndexOf(methods, CdpMethods.DomGetBoxModel));
    }

    /// <summary>Review 6: whatever a local server answers, the discovery probe gives "no endpoint" instead of an error.</summary>
    [Fact]
    public async Task Probe_of_an_odd_local_server_returns_nothing()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Ct);
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], Ct); // the request line is enough
            var body = "{}"u8.ToArray();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=bogus-charset\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), Ct);
            await stream.WriteAsync(body, Ct);
        }, Ct);
        try
        {
            using var host = new WindowsCdpHost();
            Assert.Null(await host.HttpGetAsync(new Uri($"http://127.0.0.1:{port}/json/version"), TimeSpan.FromSeconds(2), Ct));
            Assert.Null(await host.HttpGetAsync(new Uri("http://192.168.1.1:9222/json/version"), TimeSpan.FromSeconds(2), Ct)); // never off-loopback
            await serve;
        }
        finally
        {
            listener.Stop();
        }
    }
}
