using System.Text.Json;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S16 end to end: the real <c>uix.exe</c> daemon reads the MSAA TestApp through IAccessible/IAccessible2 across processes –
/// <c>msaa::</c> selectors with child ids and <c>attr.*</c>, the generator, properties, the path, the strict hit test
/// <c>uix at --tech msaa</c> and the driver status. Without a tech everything stays UIA (CLAUDE.md invariant 12).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliMsaaDesktopTests : IDisposable
{
    private const string Window = "window[name=\"Uix MSAA TestApp\"]";

    private readonly TestAppSession _app;

    public CliMsaaDesktopTests()
    {
        CliDesktopTests.StopDaemon();
        _app = TestAppSession.Launch(TestAppKind.Msaa);
    }

    public void Dispose()
    {
        Run("stop");
        _app.Dispose();
    }

    [Fact]
    public void Selectors_generator_props_and_path_cross_into_msaa()
    {
        var item = Match(Window + " >> msaa::list-item[childid=\"2\"]");
        Assert.Equal(("msaa", "list-item", "Rechnung 2024", "msaa"),
            (item.GetProperty("tech").GetString(), item.GetProperty("role").GetString(), item.GetProperty("name").GetString(), item.GetProperty("fw").GetString()));
        var id = item.GetProperty("elementId").GetString()!;

        var generated = Run("generate", id);
        Assert.Equal(0, generated.Exit);
        var text = generated.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        Assert.Contains(" msaa::", text, StringComparison.Ordinal);
        Assert.Equal(id, Match(text).GetProperty("elementId").GetString());

        var props = Run("props", id);
        Assert.Equal(0, props.Exit);
        Assert.Contains("ChildId", props.Out, StringComparison.Ordinal);
        Assert.Contains("Rechnung 2024", props.Out, StringComparison.Ordinal);

        var path = Run("path", id);
        Assert.Equal(0, path.Exit);
        Assert.Contains("msaa:client", path.Out, StringComparison.Ordinal);
        Assert.Contains("msaa:list-item", path.Out, StringComparison.Ordinal);

        var save = Match(Window + " > msaa::push-button[attr.id=\"save\"]");
        Assert.Equal("Speichern", save.GetProperty("name").GetString());
        Assert.Equal(0, Run("validate", Window + " >> msaa::*[attr.data-testid]").Exit);
        Assert.Equal(2, Run("validate", Window + " >> msaa::push-button[attr.id=\"nope\"]").Exit);
        Assert.Equal(2, Run("validate", Window + " >> push-button").Exit); // without msaa:: it is UIA: there is no role push-button

        var status = Run("status");
        Assert.Equal(0, status.Exit);
        Assert.Matches("drivers: uia(, cdp)?, msaa(, java)?(, ocr)?;", status.Out); // only ready drivers; cdp needs a browser with a debug port, java the Access Bridge DLL, ocr an OCR language
        Assert.Contains("msaa: ready – MSAA ready", status.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void At_with_tech_msaa_hits_the_msaa_object_and_uia_stays_the_default()
    {
        var item = Match(Window + " >> msaa::list-item[childid=\"3\"]");
        var rect = item.GetProperty("rect");
        var x = rect.GetProperty("x").GetInt32() + (rect.GetProperty("width").GetInt32() / 2);
        var y = rect.GetProperty("y").GetInt32() + (rect.GetProperty("height").GetInt32() / 2);
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root != _app.ProcessId)
        {
            Assert.Skip("Another window covers the MSAA TestApp.");
        }

        var msaa = Run("at", $"{x}", $"{y}", "--tech", "msaa");
        Assert.Equal(0, msaa.Exit);
        Assert.Contains("msaa:list-item", msaa.Out, StringComparison.Ordinal);
        Assert.Contains("Rechnung 2025", msaa.Out, StringComparison.Ordinal);

        var uia = Run("at", $"{x}", $"{y}");
        Assert.Equal(0, uia.Exit);
        Assert.DoesNotContain("msaa:", uia.Out, StringComparison.Ordinal);
    }

    private static JsonElement Match(string selector)
    {
        var validate = Run("validate", selector, "--json");
        Assert.True(validate.Exit == 0, $"{selector}: {validate.Out} {validate.Err}");
        var result = JsonDocument.Parse(validate.Out).RootElement;
        Assert.Equal(1, result.GetProperty("count").GetInt32());
        return result.GetProperty("matches")[0].Clone();
    }

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);
}
