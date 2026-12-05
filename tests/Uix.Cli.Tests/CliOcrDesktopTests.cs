using System.Globalization;
using System.Text.Json;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S25 through the real <c>uix.exe</c>: the <c>ocr</c> driver line of <c>uix status</c>, <c>ocr::</c> selectors in <c>uix validate</c> and
/// <c>uix generate</c>, <c>uix at --tech ocr</c>, and the action rules for OCR targets (AK-O4) as dry runs on a private
/// <c>--allow-actions</c> daemon – nothing is sent. Skipped without an installed OCR language.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliOcrDesktopTests : IDisposable
{
    private const string Canvas = OcrTestApp.Canvas;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-ocr", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public CliOcrDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Status_validate_generate_and_at_with_tech_ocr()
    {
        Assert.Equal(0, Run("tree", "--depth", "1", "--limit", "1").Exit); // autostart
        var status = await OcrStatusAsync();
        Assert.Matches(@"drivers: .*\bocr\b", status.Out);
        var app = Own(await OcrTestApp.LaunchAsync());
        var ink = (await app.RectsAsync()).Single(r => r.Text == "Speichern").Ink;

        var validate = Run("validate", Canvas + " >> ocr::word[name~=\"Speichern\"]", "--json");
        Assert.True(validate.Exit == 0, validate.Out + validate.Err);
        var match = JsonDocument.Parse(validate.Out).RootElement.GetProperty("matches")[0];
        Assert.Equal(("ocr", "word", "Speichern"), (match.GetProperty("tech").GetString(), match.GetProperty("role").GetString(), match.GetProperty("name").GetString()));
        Assert.Equal(2, Run("validate", Canvas + " >> ocr::word[name=\"Gibtsnicht\"]").Exit);

        var (x, y) = (Text(ink.X + (ink.Width / 2)), Text(ink.Y + (ink.Height / 2)));
        var at = Run("at", x, y, "--tech", "ocr", "--json");
        Assert.True(at.Exit == 0, at.Out + at.Err);
        var node = JsonDocument.Parse(at.Out).RootElement.GetProperty("node");
        Assert.Equal(("ocr", "Speichern", app.ProcessId), (node.GetProperty("tech").GetString(), node.GetProperty("name").GetString(), node.GetProperty("pid").GetInt32()));
        Assert.Equal("uia", JsonDocument.Parse(Run("at", x, y, "--json").Out).RootElement.GetProperty("node").GetProperty("tech").GetString());

        var generate = Run("generate", node.GetProperty("elementId").GetString()!);
        Assert.True(generate.Exit == 0, generate.Out + generate.Err);
        Assert.Contains("ocr::word[name~=\"Speichern\"]", generate.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_O4_ocr_words_are_clicked_by_hardware_and_never_typed_into()
    {
        var log = Path.Combine(_directory, "clicks.log");
        Own(await OcrTestApp.LaunchAsync(clickLog: log));

        // A daemon that may use hardware: dry runs only, nothing is sent.
        var hardware = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await OcrStatusAsync("--pipe", hardware.Pipe);
        await using var client = await hardware.ConnectAsync();
        var target = Canvas + " >> ocr::word[name~=\"Speichern\"]";
        var click = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = target, DryRun = true }, Ct);
        var focus = await client.InvokeAsync<ActionResult>(UixMethods.ActionFocus, new FocusParams { Selector = target, DryRun = true }, Ct);
        foreach (var plan in new[] { click, focus })
        {
            Assert.Equal((ActionMode.Hardware, "sendInput.click", false), (plan.Mode, plan.Method, plan.Executed));
            Assert.Equal(("ocr", "Speichern"), (plan.Target.Tech, plan.Target.Name));
        }

        foreach (var (method, extra) in new[]
                 {
                     (UixMethods.ActionType, "\"text\":\"x\","),
                     (UixMethods.ActionInvoke, ""),
                     (UixMethods.ActionSelect, ""),
                     (UixMethods.ActionSendKeys, "\"keys\":\"Enter\","),
                 })
        {
            var refused = await hardware.RawAsync(method, $$"""{"selector":{{Json(target)}},{{extra}}"dryRun":true,"timeoutMs":0}""");
            Assert.True(ActionDaemon.Reason(refused) == "noSemanticEquivalent", $"{method}: {refused}");
        }

        var semantic = await hardware.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(target)}},"mode":"semantic","dryRun":true,"timeoutMs":0}""");
        Assert.Equal("noSemanticEquivalent", ActionDaemon.Reason(semantic));

        // Without hardware there is no way at all; the CLI reports it like any other refused action.
        var noHardware = Own(await ActionDaemon.StartAsync(_directory));
        var cli = Run("click", target, "--pipe", noHardware.Pipe, "--dry-run");
        Assert.True(cli.Exit == 4, $"exit {cli.Exit}: {cli.Out}{cli.Err}");
        Assert.False(File.Exists(log) && File.ReadAllLines(log).Length > 0, "an OCR word was clicked");
    }

    public void Dispose()
    {
        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            _resources[i].Dispose();
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    /// <summary><c>uix status</c> once the background probe of the OCR driver has finished; skips without an OCR language.</summary>
    private static async Task<CliDesktopTests.CliResult> OcrStatusAsync(params string[] options)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var status = Run(["status", .. options]);
            Assert.True(status.Exit == 0, status.Out + status.Err);
            if (status.Out.Contains("ocr: ready", StringComparison.Ordinal))
            {
                return status;
            }

            if (DateTime.UtcNow > deadline)
            {
                Assert.Skip("The OCR driver is not ready (no OCR language installed?): " + status.Out);
            }

            await Task.Delay(200, Ct);
        }
    }

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Json(string value) => JsonSerializer.Serialize(value);

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }
}
