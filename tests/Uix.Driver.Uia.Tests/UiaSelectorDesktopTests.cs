using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>The selector engine with the real UIA driver against the WPF and WinForms TestApps (SPEC §5.4/§5.5).</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaSelectorDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"]";
    private const string WinForms = "window[process=\"Uix.TestApp.WinForms.exe\"]";

    private readonly TestAppSession _wpf = TestAppSession.Launch();
    private readonly TestAppSession _winForms = TestAppSession.Launch(TestAppKind.WinForms);
    private readonly UiaDriver _driver = new();
    private readonly DriverRegistry _drivers;

    public UiaSelectorDesktopTests() => _drivers = new DriverRegistry([new UiaSelectorDriver(_driver)], UiaDriver.TechName);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<MatchResult> MatchAsync(string text)
    {
        var analysis = SelectorEngine.Analyze(text, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, cancellationToken: Ct);
    }

    private async Task<UiaNode[]> NodesAsync(string text) => (await MatchAsync(text)).Matches.Cast<UiaNode>().ToArray();

    [Fact]
    public async Task Button_by_process_and_aid()
    {
        var result = await MatchAsync($"{Wpf} >> button[aid=\"ClickTargetButton\"]");
        var button = Assert.IsType<UiaNode>(Assert.Single(result.Matches));
        Assert.Equal(("button", "Click me", _wpf.ProcessId), (button.Role, button.Element.Info.Name, button.Element.Info.ProcessId));
        Assert.Equal([1, 1], result.SegmentCandidates);
    }

    [Fact]
    public async Task Regex_and_nth_on_list_items()
    {
        Assert.Equal(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003"],
            (await NodesAsync($"window[aid=\"MainWindow\"] >> listitem[name=~\"^Rechnung \\d+$\"]")).Select(n => n.Element.Info.Name));
        Assert.Equal(["Rechnung 1002"],
            (await NodesAsync($"window[aid=\"MainWindow\"] >> list[aid=\"ItemsList\"] > listitem[name=~\"^Rechnung \\d+$\"]:nth(2)")).Select(n => n.Element.Info.Name));
    }

    [Fact]
    public async Task Case_insensitive_and_unicode()
    {
        Assert.Single(await NodesAsync($"{Wpf} >> button[name=\"CLICK ME\" i]"));
        Assert.Empty(await NodesAsync($"{Wpf} >> button[name=\"CLICK ME\"]"));
        Assert.Equal(["Ümlaut-Eintrag äöü ß"], (await NodesAsync($"{Wpf} >> listitem[name*=\"äöü\"]")).Select(n => n.Element.Info.Name));
    }

    [Fact]
    public async Task Delegated_exact_filters_agree_with_engine_side_filters()
    {
        // '=' runs as a UIA condition, '^=' and ' i' in the engine: both must find the same elements.
        foreach (var (exact, engine) in new[]
                 {
                     ("button[aid=\"ClickTargetButton\"]", "button[aid^=\"ClickTargetButton\"]"),
                     ("listitem[name=\"Rechnung 1001\"]", "listitem[name=\"rechnung 1001\" i]"),
                     ("*[fw=\"WPF\", aid=\"NameTextBox\"]", "*[fw$=\"PF\", aid*=\"NameTextBox\"]"),
                     ("checkbox", "*[aid=\"NewsletterCheckBox\"]"),
                 })
        {
            var a = await NodesAsync($"{Wpf} >> {exact}");
            var b = await NodesAsync($"{Wpf} >> {engine}");
            Assert.NotEmpty(a);
            Assert.Equal(a.Select(n => n.Identity), b.Select(n => n.Identity));
        }
    }

    [Fact]
    public async Task Spatial_anchors_and_labeledby_find_the_unnamed_form_fields()
    {
        // AK-A1 (SPEC-PHASE2 \10) on the real UIA tree: the TestApp form has edits without aid/name next to static labels.
        var vorname = Assert.Single(await NodesAsync($"{Wpf} >> edit:right-of(text[name=\"Vorname:\"])"));
        var nachname = Assert.Single(await NodesAsync($"{Wpf} >> edit:right-of(text[name=\"Nachname:\"])"));
        var iban = Assert.Single(await NodesAsync($"{Wpf} >> edit:right-of(text[name=\"IBAN:\"]):left-of(button[name=\"Prüfen\"])"));
        var comment = Assert.Single(await NodesAsync($"{Wpf} >> edit:below(text[name=\"Kommentar:\"])"));
        Assert.Equal(4, new[] { vorname, nachname, iban, comment }.Select(n => n.Identity).Distinct().Count());
        Assert.All(new[] { vorname, nachname, iban, comment }, n => Assert.Null(n.Element.Info.Name));
        Assert.True(vorname.Bounds!.Value.Top < nachname.Bounds!.Value.Top, "snapshot rectangles come with the search");

        // labeledby: the edit's name stays empty, its label is only reachable via UIA LabeledBy.
        var labelled = Assert.Single(await NodesAsync($"{Wpf} >> edit[labeledby=\"Benutzername:\"]"));
        Assert.Equal(("Benutzername:", (string?)null), (labelled.GetAttribute("labeledby"), labelled.Element.Info.Name));

        // Searches that do not filter labeledby never read labels (one extra round trip per labelled element).
        Assert.All(await NodesAsync($"{Wpf} >> edit"), n => Assert.Null(n.Element.Info.LabeledBy));
        Assert.Null((await NodesAsync($"{Wpf} >> edit:below(text[name=\"Benutzername:\"]):nth(1)")).Single().Element.Info.LabeledBy);
    }

    [Fact]
    public async Task Child_combinator_uses_the_control_view()
    {
        // The StackPanel and DockPanel are not control elements: the buttons are control-view children of the window.
        var buttons = await NodesAsync($"{Wpf} > button");
        Assert.Equal(["ClickTargetButton", "FreezeButton"], buttons.Select(n => n.Element.Info.AutomationId));

        // Matches the tree view exactly.
        var window = (await NodesAsync(Wpf)).Single();
        var children = await _driver.GetChildrenAsync(window.Element.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Equal(children.Where(c => c.Info.Role == "button").Select(c => c.IdentityKey), buttons.Select(n => n.Identity));
    }

    [Fact]
    public async Task Descendant_search_equals_the_control_view_tree_in_document_order()
    {
        // FindAll(Descendants, IsControlElement) must give exactly what walking the tree view gives (same order).
        var window = (await NodesAsync(Wpf)).Single();
        var expected = new List<string>();
        async Task WalkAsync(object element)
        {
            foreach (var child in await _driver.GetChildrenAsync(element, UiaTreeView.Control, cancellationToken: Ct))
            {
                expected.Add(child.IdentityKey);
                await WalkAsync(child.NativeElement);
            }
        }

        await WalkAsync(window.Element.NativeElement);
        var found = await NodesAsync($"{Wpf} >> *");
        Assert.True(expected.Count > 500, $"only {expected.Count} control-view descendants");
        Assert.Equal(expected, found.Select(n => n.Identity));
        Assert.Contains("Clicks: 0", (await NodesAsync($"{Wpf} >> text")).Select(n => n.Element.Info.Name));
    }

    [Fact]
    public async Task WinForms_controls_tree_items_and_process_key()
    {
        Assert.Single(await NodesAsync($"{WinForms} >> button[aid=\"OkButton\"]"));
        Assert.Equal(5, (await NodesAsync($"{WinForms} >> list[aid=\"ItemsListBox\"] > listitem")).Length);
        Assert.Equal(["Rechnungen", "Gutschriften"],
            (await NodesAsync($"{WinForms} >> treeitem[name=\"Dokumente\"] > treeitem")).Select(n => n.Element.Info.Name));
        Assert.All(await NodesAsync($"{WinForms} >> *[process=\"uix.testapp.winforms.exe\" i]"),
            n => Assert.Equal(_winForms.ProcessId, n.Element.Info.ProcessId));
    }

    [Fact]
    public async Task Leading_descendant_searches_the_whole_desktop()
    {
        var hits = await NodesAsync(">> button[aid=\"ClickTargetButton\"]");
        Assert.Contains(hits, n => n.Element.Info.ProcessId == _wpf.ProcessId);
    }

    [Fact]
    public async Task A_hung_app_is_skipped_with_a_warning_and_other_apps_still_match()
    {
        var hangEvent = $@"Local\Uix.SelectorTests.Hang.{Guid.NewGuid():N}";
        using var hang = new EventWaitHandle(false, EventResetMode.AutoReset, hangEvent);
        using var hung = TestAppSession.Launch(TestAppKind.Wpf, $"--hang-event {hangEvent} --hang-ms 12000");
        hang.Set();
        await Task.Delay(300, Ct);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await MatchAsync(">> button[aid=\"OkButton\"]");
        sw.Stop();

        Assert.True(result.Matches.Count == 1,
            $"{result.Matches.Count} matches after {sw.Elapsed.TotalSeconds:0.0}s; {string.Join(" | ", result.Diagnostics.Select(d => d.Message))}");
        var ok = Assert.IsType<UiaNode>(result.Matches[0]);
        Assert.Equal(_winForms.ProcessId, ok.Element.Info.ProcessId);

        // S8: the top-level windows come from Win32 with a WM_NULL probe, so the hung window is detected at once and
        // reported as skipped instead of holding up (or failing) the whole selector.
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.PartialResult, warning.Code);
        Assert.Contains($"[{hung.ProcessId}]) did not respond", warning.Message);
        TestContext.Current.TestOutputHelper?.WriteLine($"with a hung app: {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed.TotalSeconds:0.0}s");
    }

    [Fact]
    public async Task First_segment_only_matches_top_level_windows()
    {
        Assert.Empty(await NodesAsync("button[aid=\"ClickTargetButton\"]"));
        var windows = await NodesAsync("window[aid=\"MainWindow\"]");
        Assert.Contains(windows, n => n.Element.Info.ProcessId == _wpf.ProcessId);
    }

    [Fact]
    public async Task Vocabulary_matches_the_driver_roles()
    {
        Assert.True(UiaVocabulary.Instance.IsKnownRole("listitem"));
        Assert.True(UiaVocabulary.Instance.IsKnownRole("SplitButton"));
        Assert.False(UiaVocabulary.Instance.IsKnownRole("fancybutton"));
        Assert.Equal(["aid", "name", "labeledby", "class", "fw", "process"], UiaVocabulary.Instance.Keys);
        Assert.True(UiaRoles.TryGetControlType("TreeItem", out var treeItem));
        Assert.Equal("treeitem", UiaRoles.FromControlType(treeItem));
        Assert.False(UiaRoles.TryGetControlType("unknown", out _));

        var criteria = UiaSelectorDriver.CriteriaFor(SelectorParser.Parse("button[aid=\"a\", name=\"b\" i, process=\"p\", class^=\"c\", FW=\"WPF\"]").Ast!.Steps[0].Segment);
        Assert.Equal(FlaUI.Core.Definitions.ControlType.Button, criteria.ControlType);
        Assert.Equal([("aid", "a"), ("fw", "WPF")], criteria.Exact);
    }

    [Fact]
    public async Task Elements_of_a_closed_app_yield_no_candidates_instead_of_errors()
    {
        var window = (await NodesAsync(WinForms)).Single();
        _winForms.Close();
        var driver = new UiaSelectorDriver(_driver);
        var ast = SelectorParser.Parse("button").Ast!;
        Assert.Empty((await driver.FindAsync(window, ast.Steps[0].Segment, Combinator.Descendant, Ct)).Candidates);
        Assert.Empty((await driver.FindAsync(window, ast.Steps[0].Segment, Combinator.Child, Ct)).Candidates);
        Assert.Empty(await NodesAsync(WinForms));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _wpf.Dispose();
        _winForms.Dispose();
    }
}
