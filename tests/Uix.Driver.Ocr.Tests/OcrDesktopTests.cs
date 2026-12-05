using System.Threading.Channels;
using Uix.Client;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Ocr.Tests;

/// <summary>
/// AK-O2, AK-O3 and AK-O5 through the production router over RPC: the real UIA host, the real OCR driver (<c>Windows.Media.Ocr</c>) and
/// the GDI canvas of the WinForms TestApp (<c>--ocr</c>, no UIA children). Skipped without an installed OCR language.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class OcrDesktopTests : IAsyncDisposable
{
    /// <summary>Words drawn once on the canvas, that OCR must read exactly.</summary>
    private static readonly string[] Exact = ["Rechnung", "Nummer", "4711", "Kunde", "Müller", "GmbH", "Netto", "Brutto", "Summe", "EUR", "Speichern", "Abbrechen", "Settings", "Geheimtext", "Sichtbar"];

    private readonly UiaDriver _uia = new();
    private readonly OcrDriver _ocr;
    private readonly FakePickerPlatform _platform = new();
    private readonly string _pipe = $"uix.test.ocr.{Guid.NewGuid():N}";
    private OcrTestApp? _app;
    private DaemonServer? _server;
    private Task? _run;

    public OcrDesktopTests()
    {
        _ocr = new OcrDriver(new OcrOptions(), WindowsOcrScreen.Instance, OcrEngines.Windows, new UiaOcrHosts(_uia));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public async Task Canvas_words_are_found_with_rectangles_within_three_pixels(float scale)
    {
        await using var client = await StartAsync(scale);
        var inks = await _app!.RectsAsync();
        var result = await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word", max: 100);
        var words = result.Matches;
        foreach (var text in Exact)
        {
            var ink = inks.Single(i => i.Text == text).Ink;
            var word = words.SingleOrDefault(w => w.Name == text);
            Assert.True(word is not null, $"'{text}' not recognised at {scale:0.0}x; got: {string.Join(", ", words.Select(w => w.Name))}");
            AssertWithin(ink, word.Rect!, text);
            Assert.Equal(("ocr", "ocr", _app.ProcessId), (word.Tech, word.FrameworkId, word.Pid));
        }

        // Exact name, fuzzy name and a spatial anchor address single words.
        var exact = Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word[name=\"Abbrechen\"]")).Matches);
        AssertWithin(inks.Single(i => i.Text == "Abbrechen").Ink, exact.Rect!, "Abbrechen");
        var fuzzy = Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word[name~=\"Rechnunq\"]")).Matches);
        Assert.Equal("Rechnung", fuzzy.Name);
        var anchored = Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word[name=\"Wert\"]:right-of(ocr::word[name=\"Brutto\"])")).Matches);
        AssertWithin(inks.Where(i => i.Text == "Wert").MaxBy(i => i.Ink.X).Ink, anchored.Rect!, "Wert (right)");

        // Lines, and the generator: a unique fuzzy selector for a word, an anchor for the ambiguous "Wert".
        var line = Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " > ocr::line[name~=\"Kunde Müller GmbH\"]")).Matches);
        Assert.Equal("Kunde Müller GmbH", line.Name);
        var generated = await client.SelectorGenerateAsync(exact.ElementId, Ct);
        Assert.True(generated.Unique, generated.Text);
        Assert.EndsWith(">> ocr::word[name~=\"Abbrechen\"]", generated.Text, StringComparison.Ordinal);
        var wert = await client.SelectorGenerateAsync(anchored.ElementId, Ct);
        Assert.True(wert.Unique, wert.Text);
        Assert.Contains("ocr::word[name~=\"Wert\"]:", wert.Text, StringComparison.Ordinal);
        Assert.Equal(anchored.ElementId, Assert.Single((await ValidateAsync(client, wert.Text)).Matches).ElementId);
    }

    [Fact]
    public async Task Nothing_is_recognised_without_an_explicit_ocr_request()
    {
        await using var client = await StartAsync();
        var inks = await _app!.RectsAsync();
        var speichern = inks.Single(i => i.Text == "Speichern").Ink;
        var (x, y) = (speichern.X + (speichern.Width / 2), speichern.Y + (speichern.Height / 2));
        if (WindowProbe.ProcessIdsAt(x, y).Root != _app.ProcessId)
        {
            Assert.Skip("Another window covers the OCR TestApp.");
        }

        // Tree, plain hit tests and a picker hover without a tech.
        var window = Assert.Single((await ValidateAsync(client, "window[name=\"Uix OCR Canvas\"]")).Matches);
        Assert.DoesNotContain("ocr", window.AlternateTechs ?? []);
        var children = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = window.ElementId }, Ct);
        Assert.All(children.Nodes, n => Assert.Equal("uia", n.Tech));
        Assert.Equal("uia", (await client.ElementFromPointAsync(x, y, Ct)).Node.Tech);
        var hovers = Channel.CreateUnbounded<PickerHoverNotification>();
        client.PickerHover += n => hovers.Writer.TryWrite(n);
        await client.PickerStartAsync(Ct);
        _platform.Input!.Move(x, y);
        Assert.Equal("uia", (await hovers.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct)).Node.Tech);
        foreach (var other in inks)
        {
            _platform.Input.Move(other.Ink.X + 2, other.Ink.Y + 2); // same UIA pane: no new hover, and never OCR
        }

        await Task.Delay(500, Ct);

        await client.PickerCancelAsync(Ct);
        Assert.Equal((0, 0, 0), (_ocr.Diagnostics.Captures, _ocr.Diagnostics.Recognitions, _ocr.Diagnostics.EngineCalls));
        Assert.False(_ocr.Recognizer.IsLoaded);

        // Explicit: element.fromPoint and the picker with tech "ocr".
        var hit = (await client.ElementFromPointAsync(x, y, "ocr", Ct)).Node;
        Assert.Equal(("ocr", "word", "Speichern"), (hit.Tech, hit.Role, hit.Name));
        Assert.True(_ocr.Diagnostics.Recognitions > 0);
        var path = await client.TreeAncestorsAsync(hit.ElementId, cancellationToken: Ct);
        Assert.Equal(["uia:pane", "uia:window", "ocr:region", "ocr:line", "ocr:word"], path.Nodes.Select(n => $"{n.Tech}:{n.Role}"));

        var picked = new TaskCompletionSource<PickerPickedNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PickerPicked += n => picked.TrySetResult(n);
        await client.PickerStartAsync("ocr", Ct);
        _platform.Input!.Move(x, y);
        _platform.Input.Click(x, y);
        var result = await picked.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Assert.Equal(("ocr", "Speichern"), (result.Node.Tech, result.Node.Name));
        Assert.True(result.Unique);
        Assert.Contains(">> ocr::word[name~=\"Speichern\"]", result.Selector, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Covered_words_are_not_delivered()
    {
        await using var client = await StartAsync();
        Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word[name=\"Geheimtext\"]")).Matches);

        await _app!.CommandAsync("cover on");
        await Task.Delay(300, Ct);
        var words = (await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word")).Matches.Select(w => w.Name).ToArray();
        Assert.DoesNotContain("Geheimtext", words);
        Assert.Contains("Sichtbar", words);
        Assert.Empty((await ValidateAsync(client, "window[name=\"Uix OCR Canvas\"] >> ocr::word[name~=\"Geheimtext\"]")).Matches);

        await _app.CommandAsync("cover off");
        await Task.Delay(300, Ct);
        Assert.Single((await ValidateAsync(client, OcrTestApp.Canvas + " >> ocr::word[name=\"Geheimtext\"]")).Matches);
    }

    [Fact]
    public async Task Driver_status_names_the_language()
    {
        await using var client = await StartAsync();
        var status = Assert.Single(client.Server.DriverStatus!, s => s.Tech == "ocr");
        Assert.Equal(DriverState.Ready, status.State);
        Assert.Contains(_ocr.LastProbe!.Language!, status.Detail, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            _server.RequestShutdown();
            await _run!.WaitAsync(TimeSpan.FromSeconds(5));
        }

        _ocr.Dispose();
        _uia.Dispose();
        _app?.Dispose();
    }

    private async Task<UixClient> StartAsync(float scale = 1f)
    {
        var probe = await _ocr.ProbeAsync(Ct);
        if (probe.Language is null)
        {
            Assert.Skip($"No OCR language installed: {probe.Reason}");
        }

        if (Uix.Platform.Windows.Input.ForegroundControl.IsDesktopLocked())
        {
            Assert.Skip("The Windows session is locked: screen captures show the lock screen.");
        }

        _app = await OcrTestApp.LaunchAsync(scale);
        var service = new UiaElementService(_uia, new ElementRegistry(), foreign: [new OcrInspectionDriver(_ocr)]);
        _server = new DaemonServer(new DaemonServerOptions(_pipe, "9.9.9-test", ["picker", "multitech"]), _platform, service);
        _run = _server.RunAsync(CancellationToken.None);
        return await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "ocr-desktop", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
    }

    private static async Task<SelectorValidateResult> ValidateAsync(UixClient client, string text, int max = 100) =>
        await client.SelectorValidateAsync(new SelectorValidateParams { Text = text, MaxResults = max, TimeoutMs = 10000 }, Ct);

    private static void AssertWithin(NodeBounds ink, Rect actual, string what)
    {
        var ok = Math.Abs(actual.X - ink.X) <= 3 && Math.Abs(actual.Y - ink.Y) <= 3 &&
                 Math.Abs(actual.X + actual.Width - ink.Right) <= 3 && Math.Abs(actual.Y + actual.Height - ink.Bottom) <= 3;
        Assert.True(ok, $"{what}: OCR {actual.X},{actual.Y},{actual.Width},{actual.Height} vs ink {ink}");
    }
}
