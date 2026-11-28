using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>Tree navigation, properties and staleness against the WPF TestApp.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaTreeDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch();
    private readonly UiaDriver _driver = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Root_is_the_desktop()
    {
        var root = await _driver.GetRootAsync(cancellationToken: Ct);
        Assert.Equal("pane", root.Info.Role);
        Assert.Equal("#32769", root.Info.ClassName);
    }

    [Fact]
    public async Task Desktop_children_contain_the_TestApp_window()
    {
        var window = await FindTestAppWindowAsync();
        Assert.Equal("window", window.Info.Role);
        Assert.Equal("MainWindow", window.Info.AutomationId);
        Assert.Equal("Uix TestApp (WPF)", window.Info.Name);
        Assert.Equal("Uix.TestApp.Wpf.exe", window.Info.ProcessName);
    }

    [Theory]
    [InlineData(UiaTreeView.Control)]
    [InlineData(UiaTreeView.Raw)]
    [InlineData(UiaTreeView.Content)]
    public async Task Cached_children_match_the_tree_walker_of_the_same_view(UiaTreeView view)
    {
        // The children cache (TreeFilter + TreeScope.Children) must have the same view semantics as the walker,
        // including lifting control elements out of non-control containers.
        using var automation = new UIA3Automation();
        var walker = view switch
        {
            UiaTreeView.Raw => automation.TreeWalkerFactory.GetRawViewWalker(),
            UiaTreeView.Content => automation.TreeWalkerFactory.GetContentViewWalker(),
            _ => automation.TreeWalkerFactory.GetControlViewWalker(),
        };

        var window = await FindTestAppWindowAsync();
        foreach (var parent in await DescendantsAsync(window, view, maxDepth: 2))
        {
            var cached = await _driver.GetChildrenAsync(parent.NativeElement, view, cancellationToken: Ct);
            var expected = new List<string>();
            var native = (AutomationElement)parent.NativeElement;
            for (var child = walker.GetFirstChild(native); child is not null; child = walker.GetNextSibling(child))
            {
                expected.Add(string.Join('.', child.Properties.RuntimeId.Value));
            }

            Assert.Equal(expected, cached.Select(c => c.IdentityKey["uia:".Length..]));
        }
    }

    [Fact]
    public async Task Path_runs_from_the_desktop_to_the_button()
    {
        var button = await LocateAsync("ClickTargetButton");
        var path = await _driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct);

        Assert.Equal("#32769", path[0].Info.ClassName);
        Assert.Equal("MainWindow", path[1].Info.AutomationId);
        Assert.Equal(button.IdentityKey, path[^1].IdentityKey);
        Assert.All(path.Skip(1), p => Assert.Equal(_app.ProcessId, p.Info.ProcessId));

        // Every step is a real parent/child relation of the same view.
        for (var i = 0; i < path.Count - 1; i++)
        {
            var children = await _driver.GetChildrenAsync(path[i].NativeElement, UiaTreeView.Control, cancellationToken: Ct);
            Assert.Contains(children, c => c.IdentityKey == path[i + 1].IdentityKey);
        }
    }

    [Fact]
    public async Task Raw_path_is_at_least_as_long_as_the_control_path()
    {
        var button = await LocateAsync("ClickTargetButton");
        var control = await _driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        var raw = await _driver.GetPathAsync(button.NativeElement, UiaTreeView.Raw, cancellationToken: Ct);
        Assert.True(raw.Count >= control.Count);
        Assert.Equal(control[0].IdentityKey, raw[0].IdentityKey);
        Assert.Equal(control[^1].IdentityKey, raw[^1].IdentityKey);
    }

    /// <summary>
    /// SPEC §8 (<c>tree.children</c> ≤ 200 ms for ≤ 500 children) is dominated by the provider: the driver must cost
    /// little more than the bare cached UIA call with the same properties, and must never fall back to per-child
    /// round trips (which would take seconds here).
    /// </summary>
    [Fact]
    public async Task Children_of_a_500_item_list_cost_little_more_than_the_bare_UIA_call()
    {
        var window = await FindTestAppWindowAsync();
        var list = (await DescendantsAsync(window, UiaTreeView.Control, maxDepth: 3)).Single(e => e.Info.AutomationId == "BigList");
        var first = await _driver.GetChildrenAsync(list.NativeElement, UiaTreeView.Control, cancellationToken: Ct); // warm-up
        Assert.Equal(500, first.Count(c => c.Info.Role == "listitem"));
        Assert.Equal("Zeile 001", first.First(c => c.Info.Role == "listitem").Info.Name);

        // Bare UIA: same cache request (summary properties, Element|Children, control-view filter) in the test's own instance.
        var bareList = _app.ElementOf("BigList");
        var p = bareList.Automation.PropertyLibrary.Element;
        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Element | TreeScope.Children,
            TreeFilter = new PropertyCondition(p.IsControlElement, true),
            AutomationElementMode = AutomationElementMode.Full,
        };
        foreach (var id in new[] { p.ControlType, p.Name, p.AutomationId, p.ClassName, p.FrameworkId, p.ProcessId, p.BoundingRectangle, p.IsOffscreen, p.RuntimeId, p.IsControlElement })
        {
            cache.Add(id);
        }

        var bare = new List<double>();
        var driver = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            using (cache.Activate())
            {
                Assert.Equal(first.Count, bareList.FrameworkAutomationElement.GetUpdatedCache()!.CachedChildren.Length);
            }

            bare.Add(sw.Elapsed.TotalMilliseconds);
            sw.Restart();
            Assert.Equal(first.Count, (await _driver.GetChildrenAsync(list.NativeElement, UiaTreeView.Control, cancellationToken: Ct)).Count);
            driver.Add(sw.Elapsed.TotalMilliseconds);
        }

        var bareMedian = Median(bare);
        var driverMedian = Median(driver);
        TestContext.Current.TestOutputHelper?.WriteLine($"tree.children(500 WPF items): driver median {driverMedian:0} ms, bare UIA median {bareMedian:0} ms");
        Assert.True(driverMedian <= bareMedian * 1.25 + 15, $"driver {driverMedian:0} ms vs bare UIA {bareMedian:0} ms: too much overhead");
        Assert.True(driverMedian <= 600, $"driver {driverMedian:0} ms: per-child round trips?");
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    [Fact]
    public async Task Properties_include_identity_and_supported_patterns()
    {
        var button = await LocateAsync("ClickTargetButton");
        var result = await _driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct);
        var props = result.Properties.ToDictionary(p => p.Name);

        Assert.Equal("ClickTargetButton", props["AutomationId"].Value);
        Assert.Equal("Click me", props["Name"].Value);
        Assert.Equal("button", props["ControlType"].Value);
        Assert.Equal(UiaValueKind.Enum, props["ControlType"].Kind);
        Assert.Equal("true", props["IsEnabled"].Value);
        Assert.Equal(UiaValueKind.Rect, props["BoundingRectangle"].Kind);
        Assert.Contains("Invoke", result.Patterns);
        Assert.DoesNotContain("Toggle", result.Patterns);
        Assert.DoesNotContain(result.Properties, p => p.Name.StartsWith("Toggle.", StringComparison.Ordinal));

        var checkbox = await LocateAsync("NewsletterCheckBox");
        var checkboxProps = await _driver.GetPropertiesAsync(checkbox.NativeElement, cancellationToken: Ct);
        Assert.Contains("Toggle", checkboxProps.Patterns);
        Assert.Contains(checkboxProps.Properties, p => p is { Name: "Toggle.ToggleState", Value: "Off", Kind: UiaValueKind.Enum });
    }

    [Fact]
    public async Task Elements_of_a_closed_app_are_stale()
    {
        using var second = TestAppSession.Launch();
        var bounds = second.BoundsOf("ClickTargetButton");
        var button = await _driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.Equal(second.ProcessId, button?.Info.ProcessId);
        var window = (await _driver.GetPathAsync(button!.NativeElement, UiaTreeView.Control, cancellationToken: Ct))[1];

        second.Close();

        await Assert.ThrowsAsync<ElementStaleException>(() => _driver.DescribeAsync(button.NativeElement, cancellationToken: Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _driver.GetPropertiesAsync(button.NativeElement, cancellationToken: Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _driver.GetChildrenAsync(window.NativeElement, UiaTreeView.Control, cancellationToken: Ct));
        await Assert.ThrowsAsync<ElementStaleException>(() => _driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct));

        // The driver itself is unaffected.
        Assert.NotNull(await _driver.GetRootAsync(cancellationToken: Ct));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _app.Dispose();
    }

    private async Task<LocatedElement> FindTestAppWindowAsync()
    {
        var root = await _driver.GetRootAsync(cancellationToken: Ct);
        var windows = await _driver.GetChildrenAsync(root.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        return windows.Single(w => w.Info.ProcessId == _app.ProcessId);
    }

    private async Task<LocatedElement> LocateAsync(string automationId)
    {
        var bounds = _app.BoundsOf(automationId);
        var located = await _driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.Equal(automationId, located?.Info.AutomationId);
        return located!;
    }

    /// <summary>The element plus all descendants up to <paramref name="maxDepth"/> levels below it (breadth first).</summary>
    private async Task<List<LocatedElement>> DescendantsAsync(LocatedElement start, UiaTreeView view, int maxDepth)
    {
        var result = new List<LocatedElement> { start };
        var level = new List<LocatedElement> { start };
        for (var depth = 0; depth < maxDepth && level.Count > 0; depth++)
        {
            var next = new List<LocatedElement>();
            foreach (var element in level)
            {
                next.AddRange(await _driver.GetChildrenAsync(element.NativeElement, view, cancellationToken: Ct));
            }

            result.AddRange(next);
            level = next;
        }

        return result;
    }
}
