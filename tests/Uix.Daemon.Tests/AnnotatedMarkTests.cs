using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Daemon.Elements;
using Uix.Daemon.Screenshots;
using Uix.Daemon.Tests.Fakes;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Tests;

/// <summary>
/// Mark selection of <c>page.annotatedScreenshot</c> (S26, SPEC-PHASE5 §5.4) on hand-built captures – regressions of the S26 review:
/// one mark per id, occlusion by another top-level window of the same process, <c>truncated</c> only when <c>maxMarks</c> cut, roles
/// as tokens.
/// </summary>
public sealed class AnnotatedMarkTests
{
    private readonly FakeElementService _elements = new();
    private readonly FakeScreenCapturePlatform _screen = new() { ProcessAt = _ => 4242 };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SnapshotElement Button(string id, int y, string role = "button", long window = 0) => new()
    {
        Tech = "uia",
        Role = role,
        Name = id,
        ProcessId = 4242,
        Bounds = new NodeBounds(0, y, 80, 100),
        IsInteractive = true,
        Tag = new InspectedNode(id, id, FakeElementService.NodeFor(0), NativeWindow: window),
    };

    private async Task<AnnotatedScreenshotResult> AnnotateAsync(SnapshotElement root, int maxMarks = 50, Func<SnapshotElement, string?>? register = null) =>
        await new ScreenshotService(_elements, _screen).CaptureAnnotatedAsync(
            FakeElementService.WindowId,
            new SnapshotCapture(root, [], register ?? (e => e.Name)),
            padding: 0, maxDimension: null, maxMarks, Ct);

    private static SnapshotElement Window(long window, params SnapshotElement[] children)
    {
        var root = new SnapshotElement
        {
            Tech = "uia", Role = "window", Name = "Fake App", ProcessId = 4242, Bounds = new NodeBounds(0, 0, 800, 600), IsInteractive = true,
            Tag = new InspectedNode("w", "w", FakeElementService.Window, NativeWindow: window),
        };
        root.Children.AddRange(children);
        return root;
    }

    [Fact]
    public async Task Elements_sharing_an_id_get_one_mark()
    {
        // UIA's MSAA proxy gives simple list items the id of their list: a second mark "5" would point at another element than its legend.
        var list = Button("e:5", 0, role: "list");
        list.Children.Add(Button("e:5", 0, role: "listitem"));
        list.Children.Add(Button("e:5", 100, role: "listitem"));
        var result = await AnnotateAsync(Window(0, list, Button("e:7", 300)));

        Assert.Equal(["e:5", "e:7"], result.Marks.Select(m => m.ElementId).Order(StringComparer.Ordinal));
        Assert.False(result.Truncated);
        Assert.Equal(2, Assert.Single(_screen.Marks).Count);
    }

    [Fact]
    public async Task Another_top_level_window_of_the_same_process_covers_marks()
    {
        // A modal dialog (same process, other top-level window) over the lower half: the covered buttons get no mark.
        _screen.RootWindows[0x10] = 0x10;
        _screen.RootWindowAt = p => p.Y >= 300 ? 0x20 : 0x10;
        var result = await AnnotateAsync(Window(0x10, Button("e:100", 0), Button("e:101", 100), Button("e:103", 300), Button("e:104", 400)));

        Assert.Equal(["e:100", "e:101"], result.Marks.Select(m => m.ElementId).Order(StringComparer.Ordinal));

        // An element in its own popup window (a drop-down of the same app) is visible where that popup is.
        _screen.RootWindows[0x30] = 0x30;
        _screen.RootWindowAt = p => p.Y >= 300 ? 0x30 : 0x10;
        var popup = await AnnotateAsync(Window(0x10, Button("e:100", 0), Button("e:103", 300, window: 0x30)));
        Assert.Equal(["e:100", "e:103"], popup.Marks.Select(m => m.ElementId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Without_window_handles_the_process_decides()
    {
        _screen.ProcessAt = p => p.Y >= 300 ? 999 : 4242;
        var result = await AnnotateAsync(Window(0, Button("e:100", 0), Button("e:103", 300)));
        Assert.Equal(["e:100"], result.Marks.Select(m => m.ElementId));
    }

    [Fact]
    public async Task Truncated_means_cut_by_max_marks_only()
    {
        // Candidates without an id (registration failed) are no reason for "more interactive elements than marks".
        var unregistered = await AnnotateAsync(Window(0, Button("e:100", 0), Button("x", 100)), register: e => e.Name == "x" ? null : e.Name);
        Assert.Equal(["e:100"], unregistered.Marks.Select(m => m.ElementId));
        Assert.False(unregistered.Truncated);

        var cut = await AnnotateAsync(Window(0, Button("e:100", 0), Button("e:101", 100)), maxMarks: 1);
        Assert.Single(cut.Marks);
        Assert.True(cut.Truncated);
    }

    [Fact]
    public async Task Roles_from_application_content_become_tokens()
    {
        // CDP roles are tag names: a custom element name must not carry a line break or a fake "3 → e:7" into the legend.
        var hostile = Button("e:100", 0, role: "a" + (char)0x2028 + (char)0xA0 + "3" + (char)0xA0 + "→" + (char)0xA0 + "e:7\"" + new string('x', 60));
        var result = await AnnotateAsync(Window(0, hostile));

        var role = Assert.Single(result.Marks).Role;
        Assert.StartsWith("a__3_→_e:7_x", role, StringComparison.Ordinal);
        Assert.Equal(SnapshotRenderer.MaxTokenLength + 1, role.Length); // cut with "…"
        Assert.DoesNotContain(role, c => char.IsWhiteSpace(c) || c is '"' || char.IsControl(c));
    }
}
