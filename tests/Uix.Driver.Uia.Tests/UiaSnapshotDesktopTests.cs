using Uix.Core.Snapshots;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// <c>page.snapshot</c> capture of the UIA driver against the WPF TestApp (≈ 1070 raw Control-View elements, most of them the offscreen
/// rows of the 500-row <c>BigList</c>). Regression for the snapshot NFR (SPEC-PHASE5 §9: ≤ 1 s): the walk without offscreen content
/// must not read offscreen subtrees, and must compact to exactly the same snapshot as the complete one-call read.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaSnapshotDesktopTests : IDisposable
{
    // Driver first: if its constructor threw after the TestApp started, nothing would end the TestApp (it inherits the test host's
    // output handles and would keep `dotnet test` waiting).
    private readonly UiaDriver _driver = new();
    private readonly TestAppSession _app = TestAppSession.Launch();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pruned_capture_compacts_to_the_same_snapshot_as_the_complete_read()
    {
        var window = await FindTestAppWindowAsync();
        var complete = await _driver.GetSnapshotAsync(window.NativeElement, includeOffscreen: true, cancellationToken: Ct);
        var pruned = await _driver.GetSnapshotAsync(window.NativeElement, includeOffscreen: false, cancellationToken: Ct);

        Assert.False(complete.Incomplete);
        Assert.False(pruned.Incomplete);
        Assert.Equal(Render(complete.Root), Render(pruned.Root));
    }

    [Fact]
    public async Task Pruned_capture_leaves_offscreen_subtrees_unread()
    {
        var window = await FindTestAppWindowAsync();
        var complete = await _driver.GetSnapshotAsync(window.NativeElement, includeOffscreen: true, cancellationToken: Ct);
        var pruned = await _driver.GetSnapshotAsync(window.NativeElement, includeOffscreen: false, cancellationToken: Ct);

        var all = complete.Root.SelfAndDescendants().ToList();
        var read = pruned.Root.SelfAndDescendants().ToList();
        TestContext.Current.SendDiagnosticMessage($"complete {all.Count} elements, pruned {read.Count}");

        // The last rows of the list are scrolled away: read by the complete capture, never by the pruned one.
        Assert.Contains(all, e => e.Name == "Zeile 400" && e.IsOffscreen);
        Assert.DoesNotContain(read, e => e.Name == "Zeile 400");
        Assert.DoesNotContain(read.Skip(1), e => e.IsOffscreen);
        Assert.True(read.Count * 3 < all.Count, $"pruned {read.Count} of {all.Count} elements");

        // Every element of the pruned capture is one of the complete capture, with the same parent.
        var parents = ParentIdentities(complete.Root);
        foreach (var (identity, parent) in ParentIdentities(pruned.Root))
        {
            Assert.Equal(parents[identity], parent);
        }
    }

    public void Dispose()
    {
        _app.Dispose();
        _driver.Dispose();
    }

    /// <summary>The compacted text a client would get, with identities instead of ids (identical for both reads of one element).</summary>
    private static string Render(SnapshotElement root) =>
        SnapshotRenderer.Render(SnapshotCompactor.Compact(root, includeOffscreen: false), 2000, 100000, (element, _) => Identity(element)).Text;

    private static string Identity(SnapshotElement element) => ((UiaNode)element.Tag!).Element.IdentityKey;

    private static Dictionary<string, string?> ParentIdentities(SnapshotElement root)
    {
        var result = new Dictionary<string, string?> { [Identity(root)] = null };
        var stack = new Stack<SnapshotElement>([root]);
        while (stack.Count > 0)
        {
            var parent = stack.Pop();
            foreach (var child in parent.Children)
            {
                result[Identity(child)] = Identity(parent);
                stack.Push(child);
            }
        }

        return result;
    }

    private async Task<LocatedElement> FindTestAppWindowAsync()
    {
        var root = await _driver.GetRootAsync(cancellationToken: Ct);
        var windows = await _driver.GetChildrenAsync(root.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        return windows.Single(w => w.Info.ProcessId == _app.ProcessId);
    }
}
