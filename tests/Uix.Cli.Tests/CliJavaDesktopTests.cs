using System.Text.Json;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S17 end to end: the real <c>uix.exe</c> daemon reads the Swing TestApp through the Java Access Bridge – <c>java::</c> selectors,
/// the generator, properties, the path, <c>uix at</c> without a tech (Java claims its windows as <c>primary</c>) and the driver
/// status; a JVM without the bridge is diagnosed (AK-J2). Skips without a JDK.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliJavaDesktopTests : IDisposable
{
    private readonly List<SwingTestApp> _apps = [];

    public CliJavaDesktopTests()
    {
        SwingTestApp.SkipUnlessAvailable();
        CliDesktopTests.StopDaemon();
    }

    public void Dispose()
    {
        Run("stop");
        foreach (var app in _apps)
        {
            app.Dispose();
        }
    }

    private SwingTestApp Launch(bool bridge = true)
    {
        var app = SwingTestApp.Launch(bridge: bridge);
        _apps.Add(app);
        return app;
    }

    [Fact]
    public void Selectors_generator_props_path_and_at_reach_java()
    {
        var app = Launch();
        var tief = Match(app.Selector + " >> java::push-button[name=\"Tief\"]");
        Assert.Equal(("java", "push-button", "Tief", "java"),
            (tief.GetProperty("tech").GetString(), tief.GetProperty("role").GetString(), tief.GetProperty("name").GetString(), tief.GetProperty("fw").GetString()));
        var id = tief.GetProperty("elementId").GetString()!;

        var generated = Run("generate", id);
        Assert.Equal(0, generated.Exit);
        var text = generated.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        Assert.Contains(" java::", text, StringComparison.Ordinal);
        Assert.Equal(id, Match(text).GetProperty("elementId").GetString());

        var props = Run("props", id);
        Assert.Equal(0, props.Exit);
        Assert.Contains("VirtualName", props.Out, StringComparison.Ordinal);
        Assert.Contains("JavaVersion", props.Out, StringComparison.Ordinal);

        var path = Run("path", id);
        Assert.Equal(0, path.Exit);
        Assert.Contains("java:frame", path.Out, StringComparison.Ordinal);
        Assert.Contains("java:push-button  \"Tief\"", path.Out, StringComparison.Ordinal);

        Assert.Equal(0, Run("validate", app.Selector + " >> java::text[vname=\"Ort:\"]").Exit);
        Assert.Equal(2, Run("validate", app.Selector + " >> java::push-button[name=\"Nope\"]").Exit);
        Assert.Equal(2, Run("validate", app.Selector + " >> push-button").Exit); // without java:: it is UIA (invariant 12)

        var rect = tief.GetProperty("rect");
        var x = rect.GetProperty("x").GetInt32() + (rect.GetProperty("width").GetInt32() / 2);
        var y = rect.GetProperty("y").GetInt32() + (rect.GetProperty("height").GetInt32() / 2);
        if (Uix.Platform.Windows.WindowProbe.ProcessIdsAt(x, y).Root == app.ProcessId)
        {
            var at = Run("at", $"{x}", $"{y}");
            Assert.Equal(0, at.Exit);
            Assert.Contains("java:push-button  \"Tief\"", at.Out, StringComparison.Ordinal);
            var uia = Run("at", $"{x}", $"{y}", "--tech", "uia");
            Assert.Equal(0, uia.Exit);
            Assert.DoesNotContain("java:", uia.Out, StringComparison.Ordinal);
        }

        var status = Run("status");
        Assert.Equal(0, status.Exit);
        Assert.Matches("drivers: uia(, cdp)?, msaa, java(, ocr)?;", status.Out);
        Assert.Contains("java: ready – Java Access Bridge", status.Out, StringComparison.Ordinal);
        Assert.Contains("(running)", status.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Jvm_without_the_bridge_is_diagnosed_in_the_status()
    {
        if (SwingTestApp.BridgeEnabledForAllJvms)
        {
            Assert.Skip("The Access Bridge is enabled for all JVMs of this user (jabswitch): every JVM loads it.");
        }

        var app = Launch(bridge: false);
        Assert.Equal(2, Run("validate", app.Selector + " >> java::*").Exit);
        Assert.Equal(0, Run("validate", app.Selector).Exit); // the daemon stays usable, the window stays UIA
        var status = Run("status");
        Assert.Equal(0, status.Exit);
        Assert.Contains($"(pid {app.ProcessId}): the Access Bridge is not enabled in this JVM", status.Out, StringComparison.Ordinal);
        Assert.Contains("jabswitch -enable", status.Out, StringComparison.Ordinal);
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
