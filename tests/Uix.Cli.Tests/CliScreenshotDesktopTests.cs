using System.Diagnostics;
using System.Text.Json;
using Uix.Tests.Shared;
using static Uix.Cli.Tests.CliDesktopTests;

namespace Uix.Cli.Tests;

/// <summary>
/// <c>uix screenshot</c> (S10, AK-S1) end-to-end: the real daemon resolves selectors and element ids through UIA and
/// captures the WPF TestApp's colour swatch (software rendering, see the TestApp's arguments).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliScreenshotDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"]";
    private const string SwatchSelector = Wpf + " >> text[aid=\"ColorSwatch\"]";

    private readonly TestAppSession _app;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"uix-screenshot-{Guid.NewGuid():N}");

    public CliScreenshotDesktopTests()
    {
        StopDaemon();
        _app = TestAppSession.Launch(TestAppKind.Wpf, "--software-rendering");
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public async Task Selector_screenshot_is_written_as_png_with_the_swatch_colours()
    {
        var swatch = _app.BoundsOf("ColorSwatch");
        await Swatch.WaitUntilPaintedAsync(swatch);
        var file = Path.Combine(_dir, "swatch.png");

        var result = Run("screenshot", SwatchSelector, "--out", file);

        Assert.Equal(0, result.Exit);
        Assert.Matches(@"^wrote .+swatch\.png \(\d+x\d+, rect=\d+,\d+,\d+,\d+, scale=1\)", result.Out);
        var image = PngTestDecoder.Decode(File.ReadAllBytes(file));
        Assert.Equal((swatch.Width, swatch.Height), (image.Width, image.Height));
        Swatch.AssertQuadrants(image);
        Assert.DoesNotContain("occluded", result.Err);
    }

    [Fact]
    public async Task Element_id_with_padding_and_max_dimension_as_json()
    {
        var swatch = _app.BoundsOf("ColorSwatch");
        await Swatch.WaitUntilPaintedAsync(swatch);
        var validate = Run("validate", SwatchSelector, "--json");
        Assert.Equal(0, validate.Exit);
        var elementId = JsonDocument.Parse(validate.Out).RootElement.GetProperty("matches")[0].GetProperty("elementId").GetString()!;
        var file = Path.Combine(_dir, "small.png");

        var result = Run("screenshot", elementId, "--out", file, "--max-dimension", "16", "--json");

        Assert.Equal(0, result.Exit);
        using var json = JsonDocument.Parse(result.Out);
        var root = json.RootElement;
        Assert.Equal(Path.GetFullPath(file), root.GetProperty("path").GetString());
        Assert.Equal("image/png", root.GetProperty("mimeType").GetString());
        Assert.Equal(16, root.GetProperty("width").GetInt32());
        Assert.Equal(8, root.GetProperty("height").GetInt32());
        Assert.False(root.GetProperty("occluded").GetBoolean());
        Assert.False(root.TryGetProperty("data", out _));
        Assert.Equal(swatch.X, root.GetProperty("rect").GetProperty("x").GetInt32());
        Swatch.AssertQuadrants(PngTestDecoder.Decode(File.ReadAllBytes(file)));

        var padded = Run("screenshot", elementId, "--out", file, "--padding", "4", "--json");
        Assert.Equal(0, padded.Exit);
        var rect = JsonDocument.Parse(padded.Out).RootElement.GetProperty("rect");
        Assert.Equal((swatch.X - 4, swatch.Width + 8), (rect.GetProperty("x").GetInt32(), rect.GetProperty("width").GetInt32()));
    }

    [Fact]
    public async Task Rect_to_stdout_writes_only_png_bytes()
    {
        var swatch = _app.BoundsOf("ColorSwatch");
        await Swatch.WaitUntilPaintedAsync(swatch);
        var (exit, png, err) = RunBinary("screenshot", "--rect", $"{swatch.X},{swatch.Y},{swatch.Width},{swatch.Height}", "--out", "-");

        Assert.Equal(0, exit);
        Assert.Contains("wrote stdout", err);
        Swatch.AssertQuadrants(PngTestDecoder.Decode(png));
    }

    [Fact]
    public void Ambiguous_missing_and_stale_targets_are_reported()
    {
        var file = Path.Combine(_dir, "x.png");
        var many = Run("screenshot", Wpf + " >> button", "--out", file);
        Assert.Equal(2, many.Exit);
        Assert.Contains("matches", many.Err);
        Assert.Contains("elements; refine it", many.Err);

        var none = Run("screenshot", Wpf + " >> button[aid=\"DoesNotExist\"]", "--out", file);
        Assert.Equal(2, none.Exit);
        Assert.Contains("matches nothing", none.Err);

        var stale = Run("screenshot", "e:999999", "--out", file);
        Assert.Equal(1, stale.Exit);
        Assert.Contains("ElementStale", stale.Err);

        var neither = Run("screenshot", "--out", file);
        Assert.Equal(1, neither.Exit);
        Assert.False(File.Exists(file));

        // Review S10: a syntax error is an error (1), not "no unique match" (2), as with uix validate.
        var syntax = Run("screenshot", "window button[", "--out", file);
        Assert.Equal(1, syntax.Exit);
        Assert.Contains("SyntaxError", syntax.Err);

        // An output path that cannot be written (here: a directory) is a clean error, not a crash.
        var swatch = Run("screenshot", SwatchSelector, "--out", _dir);
        Assert.Equal(1, swatch.Exit);
        Assert.StartsWith("uix: ", swatch.Err);
        Assert.DoesNotContain("Unhandled", swatch.Err);
    }

    public void Dispose()
    {
        _app.Dispose();
        Run("stop");
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private static CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    /// <summary>Like <see cref="CliDesktopTests.Uix"/>, but stdout as raw bytes (PNG on stdout).</summary>
    private static (int Exit, byte[] Out, string Err) RunBinary(params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        using var stdout = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(stdout);
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            Assert.Fail($"uix {string.Join(' ', args)} did not exit within 30 s");
        }

        copy.GetAwaiter().GetResult();
        return (process.ExitCode, stdout.ToArray(), stderr.Result);
    }
}
