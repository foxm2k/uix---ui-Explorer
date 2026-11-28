using System.Text.Json;
using Uix.Tests.Shared;
using static Uix.Cli.Tests.CliDesktopTests;

namespace Uix.Cli.Tests;

/// <summary><c>uix generate</c> end-to-end: generated text validates (via <c>uix validate</c>) to exactly the element (AK3 over the CLI).</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliGeneratorDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"]";

    private readonly TestAppSession _wpf;
    private readonly TestAppSession _winForms;

    public CliGeneratorDesktopTests()
    {
        StopDaemon();
        _wpf = TestAppSession.Launch();
        _winForms = TestAppSession.Launch(TestAppKind.WinForms);
    }

    [Fact]
    public void Generated_selector_validates_to_the_same_element()
    {
        var id = FirstMatch($"{Wpf} >> checkbox");
        var generated = Run("generate", id);
        Assert.Equal(0, generated.Exit);
        var lines = generated.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("window[aid=\"MainWindow\", process=\"Uix.TestApp.Wpf.exe\"] >> checkbox[aid=\"NewsletterCheckBox\"]", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("alternative: ", StringComparison.Ordinal));

        Assert.Equal(id, FirstMatch(lines[0]));
    }

    [Fact]
    public void Json_and_model_output()
    {
        var id = FirstMatch($"{Wpf} >> button[name=\"Speichern\"]");
        using var json = JsonDocument.Parse(Run("generate", id, "--json").Out);
        Assert.True(json.RootElement.GetProperty("unique").GetBoolean());
        var target = json.RootElement.GetProperty("model").GetProperty("segments").EnumerateArray().Last();
        Assert.Equal(id, target.GetProperty("elementId").GetString());
        var aid = target.GetProperty("attributes").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "aid");
        Assert.True(aid.GetProperty("volatile").GetBoolean());
        Assert.False(aid.GetProperty("included").GetBoolean());

        var model = Run("generate", id, "--model");
        Assert.Matches(@"(?m)^  \[x\] window  e:\d+  \[x\] aid=MainWindow", model.Out);
        Assert.Matches(@"(?m)^  \[ \] group  e:\d+  \[ \] aid=GeneratorGroup", model.Out);
        Assert.Matches(@"(?m)^  \[x\] button  e:\d+  \[ \] aid=[0-9a-f-]{36} \(volatile\)  \[x\] name=Speichern", model.Out);
    }

    [Fact]
    public void Every_WinForms_element_with_an_aid_round_trips_over_the_cli()
    {
        var tree = Run("tree", "--process", "Uix.TestApp.WinForms.exe", "--depth", "6", "--limit", "100", "--json");
        var nodes = tree.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonDocument.Parse(l).RootElement)
            .Where(l => l.TryGetProperty("node", out var n) && n.TryGetProperty("aid", out _) && l.GetProperty("depth").GetInt32() > 0)
            .Select(l => (Id: l.GetProperty("node").GetProperty("elementId").GetString()!, Aid: l.GetProperty("node").GetProperty("aid").GetString()!))
            .ToList();
        Assert.True(nodes.Count >= 8, $"only {nodes.Count} elements with aid");

        var failures = new List<string>();
        foreach (var (id, aid) in nodes)
        {
            var generated = Run("generate", id);
            var text = generated.Out.Split('\n')[0].Trim();
            if (generated.Exit != 0 || FirstMatch(text, allowMore: true) != id)
            {
                failures.Add($"{aid}: exit {generated.Exit}, '{text}'");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void The_desktop_root_cannot_be_addressed()
    {
        using var tree = JsonDocument.Parse(Run("tree", "--depth", "0", "--json").Out.Split('\n')[0]);
        var result = Run("generate", tree.RootElement.GetProperty("node").GetProperty("elementId").GetString()!);
        Assert.Equal(1, result.Exit);
        Assert.Contains("InvalidParams: The root element itself cannot be addressed", result.Err);
    }

    public void Dispose()
    {
        _wpf.Dispose();
        _winForms.Dispose();
        Run("stop");
    }

    private static CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    /// <summary>elementId of the single match of <paramref name="selector"/> (asserts uniqueness unless allowed).</summary>
    private static string FirstMatch(string selector, bool allowMore = false)
    {
        var result = Run("validate", selector, "--json", "--max", "2");
        Assert.True(result.Exit == 0, $"validate '{selector}': {result.Err}");
        using var doc = JsonDocument.Parse(result.Out);
        if (!allowMore)
        {
            Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        }

        return doc.RootElement.GetProperty("count").GetInt32() == 1
            ? doc.RootElement.GetProperty("matches")[0].GetProperty("elementId").GetString()!
            : "(not unique)";
    }
}
