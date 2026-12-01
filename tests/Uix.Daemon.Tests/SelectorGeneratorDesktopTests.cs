using System.Diagnostics;
using Uix.Daemon.Highlight;
using Uix.Daemon.Selectors;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// AK3 audit: the generator with the real UIA driver against both TestApps. Every element with an AutomationId must get a
/// selector that validates with <c>count == 1</c> to exactly that element; interactive elements without one must reach ≥ 90 %.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class SelectorGeneratorDesktopTests : IDisposable
{
    private static readonly HashSet<string> s_interactive =
    [
        "button", "checkbox", "radiobutton", "edit", "combobox", "list", "listitem", "tree", "treeitem", "menuitem", "tabitem",
        "hyperlink", "splitbutton", "slider", "spinner", "document",
    ];

    private readonly TestAppSession _wpf = TestAppSession.Launch();
    private readonly TestAppSession _winForms = TestAppSession.Launch(TestAppKind.WinForms);
    private readonly UiaDriver _driver = new();
    private readonly UiaElementService _elements;
    private readonly SelectorService _selectors;

    public SelectorGeneratorDesktopTests()
    {
        _elements = new UiaElementService(_driver, new ElementRegistry());
        _selectors = new SelectorService(_elements, new HighlightService(NullHighlightPlatform.Instance, NullLog.Instance));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("wpf")]
    [InlineData("winforms")]
    public async Task Every_element_with_an_AutomationId_gets_a_unique_selector(string kind)
    {
        var app = kind == "wpf" ? _wpf : _winForms;
        var elements = await ElementsOfAsync(app);
        var withAid = elements.Where(e => e.AutomationId is not null).ToList();
        Assert.True(withAid.Count >= 8, $"only {withAid.Count} elements with aid");

        var failures = new List<string>();
        var durations = new List<double>();
        foreach (var element in withAid)
        {
            var (ok, text, ms) = await CheckAsync(element);
            durations.Add(ms);
            if (!ok)
            {
                failures.Add($"{element.Role} aid={element.AutomationId}: {text}");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{kind}: {withAid.Count - failures.Count}/{withAid.Count} unique, generate median {Median(durations):0} ms, max {durations.Max():0} ms");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("wpf")]
    [InlineData("winforms")]
    public async Task At_least_90_percent_of_interactive_elements_without_AutomationId_get_a_unique_selector(string kind)
    {
        var app = kind == "wpf" ? _wpf : _winForms;
        var candidates = (await ElementsOfAsync(app))
            .Where(e => e.AutomationId is null && s_interactive.Contains(e.Role) && !e.IsOffscreen)
            .Take(60)
            .ToList();
        Assert.NotEmpty(candidates);

        var failures = new List<string>();
        foreach (var element in candidates)
        {
            var (ok, text, _) = await CheckAsync(element);
            if (!ok)
            {
                failures.Add($"{element.Role} '{element.Name}': {text}");
            }
        }

        var ratio = 1.0 - ((double)failures.Count / candidates.Count);
        TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: {ratio:P0} of {candidates.Count} interactive elements without aid unique");
        Assert.True(ratio >= 0.9, $"{ratio:P0} unique; failures:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [Fact]
    public async Task Volatile_ids_duplicate_names_and_identical_siblings()
    {
        var elements = await ElementsOfAsync(_wpf);

        var speichern = elements.Single(e => e is { Role: "button", Name: "Speichern" });
        Assert.True(Guid.TryParse(speichern.AutomationId, out _), "the TestApp gives this button a GUID aid");
        var generated = await _selectors.GenerateAsync(speichern.ElementId, TimeSpan.FromSeconds(5), Ct);
        Assert.EndsWith(">> button[name=\"Speichern\"]", generated.Text);
        Assert.True(generated.Model.Segments[^1].Attributes.Single(a => a.Key == "aid").Volatile);

        var drucken = elements.Single(e => e is { Role: "button", Name: "Drucken" });
        Assert.EndsWith(">> button[name=\"Drucken\"]", (await _selectors.GenerateAsync(drucken.ElementId, TimeSpan.FromSeconds(5), Ct)).Text);

        var right = await _selectors.GenerateAsync(elements.Last(e => e is { Role: "button", Name: "Übernehmen" }).ElementId, TimeSpan.FromSeconds(5), Ct);
        Assert.EndsWith(">> group[aid=\"RightGroup\"] > button[name=\"Übernehmen\"]", right.Text);

        var third = await _selectors.GenerateAsync(elements.Where(e => e is { Role: "button", Name: "Löschen" }).ElementAt(2).ElementId, TimeSpan.FromSeconds(5), Ct);
        // S12a step 4b: a unique label next to the target comes before the last resort :nth(n) (SPEC-PHASE2 §5.1).
        Assert.EndsWith(">> button[name=\"Löschen\"]:below(text[name=\"Links\"])", third.Text);
        Assert.All(new[] { generated, right, third }, g => Assert.True(g.Unique));
    }

    [Fact]
    public async Task Selector_for_a_volatile_id_survives_an_app_restart()
    {
        var before = await GenerateForNameAsync(_wpf, "Speichern");
        _wpf.Close();
        using var restarted = TestAppSession.Launch();
        var after = await GenerateForNameAsync(restarted, "Speichern");
        Assert.Equal(before.Text, after.Text);

        // And the old text finds the button of the new instance.
        var validated = await _selectors.ValidateAsync(before.Text, TimeSpan.FromSeconds(5), 10, false, Ct);
        Assert.Equal(1, validated.Count);
        Assert.Equal(restarted.ProcessId, validated.Matches[0].Pid);
    }

    [Fact]
    public async Task Unnamed_form_fields_get_labeledby_or_a_spatial_anchor_instead_of_nth()
    {
        // AK-A1: the five edits of the TestApp form have no aid and no name.
        var edits = (await ElementsOfAsync(_wpf)).Where(e => e is { Role: "edit", AutomationId: null, Name: null }).ToList();
        Assert.Equal(5, edits.Count);
        var texts = new List<string>();
        foreach (var edit in edits)
        {
            var (ok, text, _) = await CheckAsync(edit);
            Assert.True(ok, text);
            Assert.DoesNotContain(":nth(", text);
            texts.Add(text[text.IndexOf(" >> ", StringComparison.Ordinal)..text.IndexOf(" (unique", StringComparison.Ordinal)]);
        }

        Assert.Equal(
            [
                " >> edit:right-of(text[name=\"Vorname:\"])",
                " >> edit:right-of(text[name=\"Nachname:\"])",
                " >> edit:right-of(text[name=\"IBAN:\"])",
                " >> edit[labeledby=\"Benutzername:\"]",
                " >> edit:below(text[name=\"Kommentar:\"])",
            ],
            texts);
    }

    [Fact]
    public async Task Anchor_relation_and_selector_with_the_real_driver()
    {
        var elements = await ElementsOfAsync(_wpf);
        var label = elements.Single(e => e is { Role: "text", Name: "IBAN:" });
        var check = elements.Single(e => e is { Role: "button", Name: "Prüfen" });
        var edit = elements.Where(e => e is { Role: "edit", AutomationId: null, Name: null }).ElementAt(2);

        var rightOf = await _selectors.AnchorAsync(edit.ElementId, label.ElementId, null, TimeSpan.FromSeconds(5), Ct);
        Assert.Equal((SpatialRelation.RightOf, "text[name=\"IBAN:\"]", true), (rightOf.Anchor.Relation, rightOf.Anchor.Selector, rightOf.Unique));
        var leftOf = await _selectors.AnchorAsync(edit.ElementId, check.ElementId, null, TimeSpan.FromSeconds(5), Ct);
        Assert.Equal((SpatialRelation.LeftOf, "button[name=\"Prüfen\"]"), (leftOf.Anchor.Relation, leftOf.Anchor.Selector));
    }

    [Fact]
    public async Task Generation_is_fast_enough_for_the_picker()
    {
        var elements = await ElementsOfAsync(_wpf);
        var sample = elements.Where(e => e.AutomationId is not null).Take(10).ToList();
        await _selectors.GenerateAsync(sample[0].ElementId, TimeSpan.FromSeconds(5), Ct); // warm-up
        var durations = new List<double>();
        foreach (var element in sample)
        {
            var sw = Stopwatch.StartNew();
            await _selectors.GenerateAsync(element.ElementId, TimeSpan.FromSeconds(5), Ct);
            durations.Add(sw.Elapsed.TotalMilliseconds);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"generate: median {Median(durations):0} ms, max {durations.Max():0} ms");
        Assert.True(Median(durations) < 500, $"median {Median(durations):0} ms");
        Assert.True(durations.Max() < ProtocolBudgetMs, $"max {durations.Max():0} ms exceeds the picker budget");
    }

    [Fact]
    public async Task Model_and_build_round_trip_with_the_real_driver()
    {
        var checkbox = (await ElementsOfAsync(_wpf)).Single(e => e.AutomationId == "NewsletterCheckBox");
        var generated = await _selectors.GenerateAsync(checkbox.ElementId, TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(generated.Text, _selectors.Build(generated.Model).Text);

        var relinked = await _selectors.ModelAsync(checkbox.ElementId, "window[process=\"Uix.TestApp.Wpf.exe\"] > group > checkbox", TimeSpan.FromSeconds(5), Ct);
        Assert.Empty(relinked.Diagnostics);
        Assert.Equal("window[process=\"Uix.TestApp.Wpf.exe\"] > group > checkbox", _selectors.Build(relinked.Model).Text);
        Assert.Equal(generated.Model.Segments.Select(s => s.ElementId), relinked.Model.Segments.Select(s => s.ElementId));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _wpf.Dispose();
        _winForms.Dispose();
    }

    private const int ProtocolBudgetMs = Protocol.ProtocolLimits.PickerGenerateTimeoutMs;

    private async Task<SelectorGenerateResult> GenerateForNameAsync(TestAppSession app, string name) =>
        await _selectors.GenerateAsync((await ElementsOfAsync(app)).Single(e => e.Role == "button" && e.Name == name).ElementId, TimeSpan.FromSeconds(5), Ct);

    /// <summary>Generate, then validate the text: unique, and the single match is the element itself.</summary>
    private async Task<(bool Ok, string Text, double Ms)> CheckAsync(NodeSummary element)
    {
        var sw = Stopwatch.StartNew();
        var generated = await _selectors.GenerateAsync(element.ElementId, TimeSpan.FromSeconds(5), Ct);
        var ms = sw.Elapsed.TotalMilliseconds;
        var validated = await _selectors.ValidateAsync(generated.Text, TimeSpan.FromSeconds(5), 2, false, Ct);
        var ok = generated.Unique && validated.Count == 1 && validated.Matches[0].ElementId == element.ElementId;
        return (ok, $"{generated.Text} (unique={generated.Unique}, count={validated.Count})", ms);
    }

    /// <summary>All Control-View elements of the app's main window (window included), depth first.</summary>
    private async Task<List<NodeSummary>> ElementsOfAsync(TestAppSession app)
    {
        var root = (await _elements.GetRootsAsync(TreeView.Control, Ct))[0];
        var window = (await _elements.GetChildrenAsync(root.ElementId, TreeView.Control, 0, 5000, Ct)).Nodes.Single(n => n.Pid == app.ProcessId);
        var result = new List<NodeSummary> { window };
        await WalkAsync(window);
        return result;

        async Task WalkAsync(NodeSummary parent)
        {
            foreach (var child in (await _elements.GetChildrenAsync(parent.ElementId, TreeView.Control, 0, 5000, Ct)).Nodes)
            {
                result.Add(child);
                await WalkAsync(child);
            }
        }
    }

    private static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
}
