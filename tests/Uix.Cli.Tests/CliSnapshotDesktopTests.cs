using System.Globalization;
using System.Text.Json;
using Uix.Client;
using Uix.Driver.Uia;
using Uix.Platform.Windows.Imaging;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// <c>uix snapshot</c> and <c>uix screenshot --annotate</c> (S26, AK-V1/AK-V2) against the WPF TestApp and a private read-only daemon
/// (<c>--exit-with</c> the test host): the snapshot names every interactive element with an id that works in <c>action.*</c> dry runs,
/// and the marks of the annotated PNG lie where the legend says.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliSnapshotDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"]";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"uix-snapshot-{Guid.NewGuid():N}");
    private readonly List<IDisposable> _resources = [];

    public CliSnapshotDesktopTests() => Directory.CreateDirectory(_directory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    [Fact]
    public async Task Snapshot_names_every_interactive_element_with_an_id_usable_in_dry_runs()
    {
        Own(TestAppSession.Launch(TestAppKind.Wpf));
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));

        var result = Run("snapshot", Wpf, "--json", "--pipe", daemon.Pipe);

        Assert.True(result.Exit == 0, result.Err);
        var snapshot = JsonSerializer.Deserialize<PageSnapshotResult>(result.Out, UixJson.Options)!;
        TestContext.Current.SendDiagnosticMessage(snapshot.Text);
        Assert.True(snapshot.Text.Length <= ProtocolLimits.DefaultSnapshotChars, $"{snapshot.Text.Length} characters");
        Assert.InRange(snapshot.Nodes.Count, 10, ProtocolLimits.DefaultSnapshotNodes);
        Assert.StartsWith("window \"Uix TestApp (WPF)\" e:", snapshot.Text, StringComparison.Ordinal);
        Assert.Contains(snapshot.Nodes, n => n is { Role: "button", Name: "Click me", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Role: "checkbox", Name: "Subscribe to newsletter", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Role: "listitem", Name: "Rechnung 1002", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Role: "group", Name: "Form", ElementId: null });
        Assert.Contains(snapshot.Nodes, n => n is { Role: "edit", ElementId: not null });

        // D9: exactly the interactive roles (and the root) carry ids.
        Assert.All(snapshot.Nodes.Skip(1), n => Assert.Equal(UiaVocabulary.Instance.IsInteractiveRole(n.Role), n.ElementId is not null));

        // AK-V1: every id goes straight into action.* – the read-only daemon plans the dry run for that very element.
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "snapshot-test", PipeName = daemon.Pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, Ct);
        foreach (var node in snapshot.Nodes.Where(n => n.ElementId is not null).Skip(1))
        {
            try
            {
                var plan = await client.ActionFocusAsync(new FocusParams { ElementId = node.ElementId!, DryRun = true, TimeoutMs = 0 }, Ct);
                Assert.Equal(node.ElementId, plan.Target.ElementId);
                Assert.False(plan.Executed);
                Assert.Equal("actionsDisabled", plan.Policy);
            }
            catch (UixRpcException ex) when (ex.Code == UixErrorCodes.NotActionable)
            {
                // Resolved, but this element cannot take focus (e.g. a disabled control): still the same element.
            }
        }
    }

    [Fact]
    public async Task Snapshot_budgets_truncate_with_a_continuation_id()
    {
        Own(TestAppSession.Launch(TestAppKind.Wpf));
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));

        var result = Run("snapshot", Wpf, "--max-nodes", "8", "--pipe", daemon.Pipe);

        Assert.True(result.Exit == 0, result.Err);
        var lines = result.Out.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        Assert.Equal(9, lines.Length);
        Assert.Matches(@"^… truncated: \d+ more nodes; call again with elementId=e:\d+ for the subtree$", lines[^1]);
        var continuation = lines[^1].Split("elementId=")[1].Split(' ')[0];
        var more = Run("snapshot", continuation, "--pipe", daemon.Pipe);
        Assert.True(more.Exit == 0, more.Err);

        // A selector that is not exactly one element is exit 2, like uix screenshot.
        Assert.Equal(2, Run("snapshot", Wpf + " >> button", "--pipe", daemon.Pipe).Exit);
    }

    [Fact]
    public async Task Annotated_screenshot_draws_the_marks_where_the_legend_says()
    {
        var app = Own(TestAppSession.Launch(TestAppKind.Wpf, "--software-rendering"));
        await Swatch.WaitUntilPaintedAsync(app.BoundsOf("ColorSwatch"));
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));
        var file = Path.Combine(_directory, "marks.png");

        var result = Run("screenshot", Wpf, "--annotate", "--max-dimension", "800", "--out", file, "--json", "--pipe", daemon.Pipe);

        Assert.True(result.Exit == 0, result.Err);
        using var json = JsonDocument.Parse(result.Out);
        var root = json.RootElement;
        var marks = root.GetProperty("marks").Deserialize<ScreenshotMark[]>(UixJson.Options)!;
        var scale = root.GetProperty("scale").GetDouble();
        var area = root.GetProperty("rect").Deserialize<Rect>(UixJson.Options)!;
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.InRange(marks.Length, 5, ProtocolLimits.DefaultScreenshotMarks);
        Assert.Equal(marks.Length, marks.Select(m => m.ElementId).Distinct().Count());
        foreach (var mark in marks)
        {
            Assert.Equal(mark.ElementId, $"e:{mark.Label.ToString(CultureInfo.InvariantCulture)}");
            Assert.InRange(mark.ImageRect.X, Math.Floor((mark.Rect.X - area.X) * scale) - 1, Math.Floor((mark.Rect.X - area.X) * scale) + 1);
            Assert.InRange(mark.ImageRect.Y, Math.Floor((mark.Rect.Y - area.Y) * scale) - 1, Math.Floor((mark.Rect.Y - area.Y) * scale) + 1);
        }

        // AK-V2: after scaling, the frame of "Click me" runs along its image rectangle in its palette colour.
        var image = PngTestDecoder.Decode(File.ReadAllBytes(file));
        Assert.Equal((root.GetProperty("width").GetInt32(), root.GetProperty("height").GetInt32()), (image.Width, image.Height));
        var index = Array.FindIndex(marks, m => m is { Role: "button", Name: "Click me" });
        Assert.True(index >= 0, "no mark on 'Click me'");
        var box = marks[index].ImageRect;
        var color = SetOfMarkRenderer.Palette[index % SetOfMarkRenderer.Palette.Count];
        var perimeter = Perimeter(box).ToList();
        var matching = perimeter.Count(p => Rgb(image, p.X, p.Y) == color);
        Assert.True(matching >= perimeter.Count * 0.6, $"{matching} of {perimeter.Count} frame pixels have the mark colour {color:X6}");

        // The legend on stdout without --json.
        var text = Run("screenshot", Wpf, "--annotate", "--max-marks", "3", "--out", file, "--pipe", daemon.Pipe);
        Assert.True(text.Exit == 0, text.Err);
        var legend = text.Out.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains(" → e:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, legend.Length);
        Assert.Matches(@"^\d+ → e:\d+ \w+", legend[0]);
        Assert.Contains("more interactive elements than marks", text.Out);

        // Review S26: --json with the PNG on stdout used to be ignored silently; it is a usage error now (nothing on stdout).
        var stdoutJson = Run("screenshot", Wpf, "--annotate", "--out", "-", "--json", "--pipe", daemon.Pipe);
        Assert.Equal(1, stdoutJson.Exit);
        Assert.Contains("--json needs --out <file>", stdoutJson.Err, StringComparison.Ordinal);
        Assert.Empty(stdoutJson.Out);
    }

    [Fact]
    public async Task NFR_snapshot_within_one_second_and_annotated_full_hd_screenshot_within_400_ms()
    {
        // WPF: ~1000 raw elements (the 500-row list) – more than the 300 of the NFR; WinForms with 500 px padding: a ~Full HD area.
        Own(TestAppSession.Launch(TestAppKind.Wpf));
        Own(TestAppSession.Launch(TestAppKind.WinForms, "--position 1400,140"));
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "snapshot-nfr", PipeName = daemon.Pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, Ct);

        var snapshots = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var result = await client.PageSnapshotAsync(new PageSnapshotParams { Selector = Wpf }, Ct);
            snapshots.Add(result.DurationMs);
        }

        var winForms = (await client.SelectorValidateAsync(new SelectorValidateParams { Text = "window[process=\"Uix.TestApp.WinForms.exe\"]", TimeoutMs = 5000 }, Ct))
            .Matches.Single().ElementId;
        var shots = new List<double>();
        AnnotatedScreenshotResult? shot = null;
        for (var i = 0; i < 4; i++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            shot = await client.PageAnnotatedScreenshotAsync(
                new AnnotatedScreenshotParams { ElementId = winForms, Padding = ProtocolLimits.MaxScreenshotPadding, MaxDimension = 8192 }, Ct);
            shots.Add(watch.Elapsed.TotalMilliseconds);
        }

        var snapshotMedian = snapshots.Skip(1).Order().ElementAt(1); // the first call warms the lane up
        var shotMedian = shots.Skip(1).Order().ElementAt(1);
        TestContext.Current.SendDiagnosticMessage(
            $"snapshot {string.Join("/", snapshots)} ms; annotated {shot!.Width}x{shot.Height} {string.Join("/", shots.Select(s => s.ToString("0", CultureInfo.InvariantCulture)))} ms, {shot.Marks.Count} marks");
        Assert.True(snapshotMedian <= 1000, $"snapshot median {snapshotMedian} ms");
        Assert.True(shotMedian <= 400, $"annotated screenshot median {shotMedian:0} ms");
        Assert.NotEmpty(shot.Marks);
    }

    public void Dispose()
    {
        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            try
            {
                _resources[i].Dispose();
            }
            catch (Exception ex)
            {
                TestContext.Current.SendDiagnosticMessage($"cleanup: {ex.Message}");
            }
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static IEnumerable<(int X, int Y)> Perimeter(Rect box)
    {
        for (var x = box.X; x < box.X + box.Width; x++)
        {
            yield return (x, box.Y);
            yield return (x, box.Y + box.Height - 1);
        }

        for (var y = box.Y + 1; y < box.Y + box.Height - 1; y++)
        {
            yield return (box.X, y);
            yield return (box.X + box.Width - 1, y);
        }
    }

    private static uint Rgb(DecodedPng image, int x, int y)
    {
        var (r, g, b) = image.Pixel(x, y);
        return ((uint)r << 16) | ((uint)g << 8) | b;
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }
}
