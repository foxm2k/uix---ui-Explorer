using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Daemon.Routing;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// The router's snapshot capture (S26, SPEC-PHASE5 §5.1) against <see cref="FakeTree.WithForeign"/>: one bulk read of the root's driver,
/// the stitched foreign content below the attach points, ids only for shown elements, <c>PartialResult</c> for failing parts.
/// </summary>
public sealed class SnapshotRoutingTests
{
    private readonly FakeNode _desktop;
    private readonly FakeNode _foreignRoot;
    private readonly FakeInspectionDriver _host;
    private readonly FakeInspectionDriver _foreign;
    private readonly FakeWindowProbe _probe = new();
    private readonly ElementRegistry _registry = new(capacity: 500);
    private readonly RoutedElementService _service;

    public SnapshotRoutingTests()
    {
        (_desktop, _foreignRoot) = FakeTree.WithForeign();
        _host = new FakeInspectionDriver(new FakeDriver(_desktop), _desktop);
        _foreign = new FakeInspectionDriver(new FakeForeignDriver(_foreignRoot), _foreignRoot)
        {
            Claim = w => w.Handle is 0x100 or 0x101 ? new WindowClaim(ClaimLevel.Supplement, Stitch: true) : WindowClaim.None,
        };
        _probe.Windows[0x100] = (0, 77, "ForeignFrame");
        _probe.Windows[0x101] = (0x100, 77, "Chrome_RenderWidgetHostHWND");
        _probe.Windows[0x102] = (0x100, 77, "Pane");
        _service = new RoutedElementService(_host, [_foreign], _registry, _probe, new ListLog(), new ManualTime());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string WindowId => _service.Register(_desktop.Descendants().Single(n => n.GetAttribute("aid") == "ForeignWindow")).ElementId;

    private static RenderedSnapshot Render(SnapshotCapture capture, int maxNodes = 300) =>
        SnapshotRenderer.Render(SnapshotCompactor.Compact(capture.Root, includeOffscreen: false), maxNodes, 12000, (e, _) => capture.Register(e));

    [Fact]
    public async Task Foreign_content_is_stitched_below_its_attach_points_with_a_tech_prefix()
    {
        var windowId = WindowId;
        var capture = await _service.CaptureSnapshotAsync(windowId, new SnapshotOptions(), Ct);
        var snapshot = Render(capture);

        Assert.Empty(capture.Warnings);
        var lines = snapshot.Text.Split('\n');
        Assert.Equal($"window \"Foreign App\" {windowId} foreign.exe", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("  button \"Speichern\" e:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("  fake:document \"Formular\"", StringComparison.Ordinal)); // below the transparent ForeignHost pane
        Assert.Contains(lines, l => l.StartsWith("    fake:button \"Speichern\" e:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("    fake:button \"Im Schatten\" e:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("  fake:document \"Zweite Seite\"", StringComparison.Ordinal)); // below the window itself
        Assert.DoesNotContain("Woanders", snapshot.Text); // attached to another window

        // Ids of a snapshot work like every other id: the fake button resolves to its driver's element.
        var fakeButton = snapshot.Nodes.First(n => n is { Element.Tech: "fake", Name: "Abbrechen" });
        var described = await _service.DescribeAsync(fakeButton.ElementId!, Ct);
        Assert.Equal(("fake", "button", "Abbrechen"), (described.Tech, described.Role, described.Name));
    }

    [Fact]
    public async Task Only_shown_elements_are_registered()
    {
        var windowId = WindowId;
        var before = _registry.Count;
        var capture = await _service.CaptureSnapshotAsync(windowId, new SnapshotOptions(), Ct);
        Assert.Equal(before, _registry.Count); // capturing registers nothing

        var snapshot = Render(capture, maxNodes: 3);
        var shownIds = snapshot.Nodes.Count(n => n.ElementId is not null && n.ElementId != windowId);
        var interactive = capture.Root.SelfAndDescendants().Count(e => e.IsInteractive);
        Assert.InRange(_registry.Count - before, shownIds, shownIds + 1); // plus the element the truncation hint names
        Assert.True(interactive > shownIds + 1, $"{interactive} interactive elements, {shownIds} shown");
    }

    [Fact]
    public async Task A_failing_foreign_part_is_left_out_with_a_PartialResult_warning()
    {
        _foreign.Stale.Add(_foreignRoot.Children[0]); // the "Formular" page vanished between claim and read
        var capture = await _service.CaptureSnapshotAsync(WindowId, new SnapshotOptions(), Ct);
        var snapshot = Render(capture);

        var warning = Assert.Single(capture.Warnings);
        Assert.Equal("PartialResult", warning.Code);
        Assert.Contains("0x101", warning.Message);
        Assert.DoesNotContain("Formular", snapshot.Text);
        Assert.Contains("Zweite Seite", snapshot.Text);
        Assert.Contains("button \"Speichern\"", snapshot.Text);
    }

    [Fact]
    public async Task Ocr_without_an_ocr_driver_is_a_TechUnavailable_warning()
    {
        var capture = await _service.CaptureSnapshotAsync(WindowId, new SnapshotOptions(IncludeOcr: true), Ct);
        Assert.Equal("TechUnavailable", Assert.Single(capture.Warnings).Code);
    }

    [Fact]
    public async Task A_vanished_root_is_stale_and_forgotten()
    {
        var windowId = WindowId;
        _host.Stale.Add(_desktop.Descendants().Single(n => n.GetAttribute("aid") == "ForeignWindow"));
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.CaptureSnapshotAsync(windowId, new SnapshotOptions(), Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _service.DescribeAsync(windowId, Ct));
    }

    [Fact]
    public async Task Stitched_content_replaces_the_host_drivers_own_copy_of_it()
    {
        // Review S26: Chromium's UIA tree holds the web content too (RootWebArea); without dropping it every web element showed twice and
        // UIA (which only knows IsPassword) could show a one-time code that the CDP part keeps secret.
        var host = _desktop.Descendants().Single(n => n.GetAttribute("aid") == "ForeignHost");
        host.Add(new FakeNode("document", ("name", "Formular")).At(0, 40, 1000, 500).Add(
            new FakeNode("edit", ("name", "Code")).At(100, 60, 200, 20),
            new FakeNode("button", ("name", "UIA-Kopie")).At(10, 100, 100, 30)));
        var window = _desktop.Descendants().Single(n => n.GetAttribute("aid") == "ForeignWindow");
        window.Add(new FakeNode("button", ("name", "Außerhalb")).At(500, 5, 80, 30)); // browser chrome outside every stitched part

        var snapshot = Render(await _service.CaptureSnapshotAsync(WindowId, new SnapshotOptions(), Ct));

        Assert.DoesNotContain("UIA-Kopie", snapshot.Text);
        Assert.DoesNotContain("edit \"Code\"", snapshot.Text);
        Assert.Contains("fake:document \"Formular\"", snapshot.Text);
        Assert.Contains("button \"Außerhalb\"", snapshot.Text);
        Assert.Contains("  button \"Speichern\" e:", snapshot.Text); // the toolbar stays
    }

    [Fact]
    public async Task Foreign_parts_that_outlast_their_budget_are_left_out_with_a_PartialResult_warning()
    {
        // Review S26: a slow stitched part (a large Java or Chromium window) used to turn the whole snapshot into a Timeout.
        _foreign.ChildrenDelay = TimeSpan.FromSeconds(30);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var capture = await _service.CaptureSnapshotAsync(WindowId, new SnapshotOptions(ForeignBudget: TimeSpan.FromMilliseconds(200)), Ct);
        var snapshot = Render(capture);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
        Assert.NotEmpty(capture.Warnings);
        Assert.All(capture.Warnings, w => Assert.Equal("PartialResult", w.Code));
        Assert.Contains(capture.Warnings, w => w.Message.Contains("budget", StringComparison.Ordinal));
        Assert.Contains("  button \"Speichern\" e:", snapshot.Text); // the host's own content is complete
        Assert.DoesNotContain("fake:", snapshot.Text);
    }

    [Fact]
    public async Task A_shallow_read_stitches_nothing()
    {
        // Review S26: below the desktop UIA reads only the top-level windows; stitching then deep-read every browser/Java window.
        _host.ShallowSubtree = true;
        var capture = await _service.CaptureSnapshotAsync(WindowId, new SnapshotOptions(), Ct);
        Assert.DoesNotContain(capture.Root.SelfAndDescendants(), e => e.Tech == "fake");
        Assert.Empty(_foreign.ClaimCalls);
    }

    [Fact]
    public async Task Protected_fields_of_the_default_walk_are_marked_password()
    {
        // Review S26: MSAA STATE_SYSTEM_PROTECTED and Java password-text are sensitive (SPEC-PHASE4 §3.6); without the state, OCR text
        // over such a field was merged into the snapshot (SnapshotCompactor.MergeOcrLines skips only password elements).
        var email = _foreignRoot.Descendants().Single(n => n.GetAttribute("attr.id") == "email");
        email.Set("protected", "");
        var subtree = await ((IInspectionDriver)_foreign).GetSubtreeAsync(_foreign.FromSelectorNode(_foreignRoot.Children[0]).Handle, includeOffscreen: false, Ct);

        var field = subtree.Root.SelfAndDescendants().Single(e => e.Bounds == new NodeBounds(100, 60, 200, 20));
        Assert.True(field.States.HasFlag(SnapshotStates.Password));
        Assert.Null(field.Value);

        var merged = new SnapshotElement { Tech = "fake", Role = "document" };
        merged.Children.Add(field);
        SnapshotCompactor.MergeOcrLines(merged, [new SnapshotElement { Tech = "ocr", Role = "line", Name = "Geheim-4711", Bounds = new NodeBounds(105, 62, 80, 16), IsInteractive = true }]);
        Assert.DoesNotContain(merged.SelfAndDescendants(), e => e.Name == "Geheim-4711");
    }

    [Fact]
    public async Task The_default_walk_marks_roles_interactive_by_the_vocabulary_and_never_reads_values()
    {
        var subtree = await ((IInspectionDriver)_foreign).GetSubtreeAsync(_foreign.FromSelectorNode(_foreignRoot.Children[0]).Handle, includeOffscreen: false, Ct);
        var all = subtree.Root.SelfAndDescendants().ToList();
        Assert.False(subtree.Incomplete);
        Assert.All(all, e => Assert.Null(e.Value));
        Assert.Equal(
            ["input", "button", "button", "input", "input", "button"],
            all.Where(e => e.IsInteractive).Select(e => e.Role));
        Assert.All(all, e => Assert.IsType<InspectedNode>(e.Tag));
    }
}
