using System.Diagnostics;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>WinForms TestApp: AutomationId = <c>Control.Name</c>, MSAA-proxied list items, tree navigation.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaWinFormsDesktopTests : IDisposable
{
    private readonly TestAppSession _app = TestAppSession.Launch(TestAppKind.WinForms);
    private readonly UiaDriver _driver = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Window_children_carry_the_control_names_as_AutomationIds()
    {
        var window = await WindowAsync();
        Assert.Equal("MainForm", window.Info.AutomationId);
        Assert.Equal("Uix TestApp (WinForms)", window.Info.Name);

        var children = await _driver.GetChildrenAsync(window.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        var byId = children.Where(c => c.Info.AutomationId is not null).ToDictionary(c => c.Info.AutomationId!, c => c.Info.Role);
        Assert.Equal("button", byId["OkButton"]);
        Assert.Equal("edit", byId["NameTextBox"]);
        Assert.Equal("checkbox", byId["NewsletterCheckBox"]);
        Assert.Equal("combobox", byId["ModeComboBox"]);
        Assert.Equal("list", byId["ItemsListBox"]);
        Assert.Equal("tree", byId["CategoryTree"]);
    }

    [Fact]
    public async Task List_box_items_and_tree_nodes_are_children()
    {
        var window = await WindowAsync();
        var children = await _driver.GetChildrenAsync(window.NativeElement, UiaTreeView.Control, cancellationToken: Ct);

        var list = children.Single(c => c.Info.AutomationId == "ItemsListBox");
        var items = await _driver.GetChildrenAsync(list.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Contains(items, i => i.Info is { Role: "listitem", Name: "Rechnung 1002" });
        Assert.Contains(items, i => i.Info is { Role: "listitem", Name: "Ümlaut-Eintrag äöü ß" });

        var tree = children.Single(c => c.Info.AutomationId == "CategoryTree");
        var roots = await _driver.GetChildrenAsync(tree.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        var documents = roots.Single(r => r.Info.Name == "Dokumente");
        var nested = await _driver.GetChildrenAsync(documents.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Equal(["Rechnungen", "Gutschriften"], nested.Where(n => n.Info.Role == "treeitem").Select(n => n.Info.Name));
    }

    [Fact]
    public async Task Picked_button_has_a_short_path_from_the_desktop()
    {
        var bounds = _app.BoundsOf("OkButton");
        var button = await _driver.ElementFromPointAsync(bounds.Center.X, bounds.Center.Y, cancellationToken: Ct);
        Assert.Equal("OkButton", button?.Info.AutomationId);
        Assert.Equal("WinForm", button!.Info.FrameworkId);

        var path = await _driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        Assert.Equal(["#32769", "MainForm", "OkButton"], path.Select(p => p.Info.AutomationId ?? p.Info.ClassName));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _app.Dispose();
    }

    private async Task<LocatedElement> WindowAsync()
    {
        var root = await _driver.GetRootAsync(cancellationToken: Ct);
        var windows = await _driver.GetChildrenAsync(root.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        return windows.Single(w => w.Info.ProcessId == _app.ProcessId);
    }
}

/// <summary>
/// UWP (SPEC §10, CLAUDE.md pitfall): the top-level window belongs to <c>ApplicationFrameHost.exe</c>, the content to
/// the app process. <c>tree.ancestors</c> must cross that boundary with per-element process names (basis of S4's anchor).
/// Uses an open Calculator or starts one; skips if Windows does not expose its content (e.g. it never got the foreground).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaUwpDesktopTests
{
    private const string FrameHost = "ApplicationFrameHost.exe";
    private const string CalculatorProcess = "CalculatorApp";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Calculator_path_crosses_from_the_frame_host_into_the_app_process()
    {
        using var driver = new UiaDriver();
        var started = false;
        try
        {
            var content = await FindCalculatorContentAsync(driver);
            if (content is null && Process.GetProcessesByName(CalculatorProcess).Length == 0)
            {
                Process.Start(new ProcessStartInfo(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App") { UseShellExecute = true });
                started = true;
                for (var i = 0; i < 30 && content is null; i++)
                {
                    await Task.Delay(500, Ct);
                    content = await FindCalculatorContentAsync(driver);
                }
            }

            if (content is null)
            {
                Assert.Skip("Calculator content is not exposed via UIA (open Calculator in the foreground and run again).");
            }

            var button = await FindFirstAsync(driver, content.Value.Content, e => e.Info is { Role: "button", AutomationId: "num7Button" }, maxDepth: 8)
                         ?? await FindFirstAsync(driver, content.Value.Content, e => e.Info.Role == "button", maxDepth: 8)
                         ?? throw new InvalidOperationException("No button found in Calculator.");
            var path = await driver.GetPathAsync(button.NativeElement, UiaTreeView.Control, cancellationToken: Ct);

            Assert.Equal("#32769", path[0].Info.ClassName);
            Assert.Equal(content.Value.Frame.IdentityKey, path[1].IdentityKey);
            Assert.Equal(FrameHost, path[1].Info.ProcessName, ignoreCase: true);
            var appWindow = path.First(p => p.Info.ClassName == "Windows.UI.Core.CoreWindow");
            Assert.Equal(CalculatorProcess + ".exe", appWindow.Info.ProcessName, ignoreCase: true);
            Assert.Equal(CalculatorProcess + ".exe", path[^1].Info.ProcessName, ignoreCase: true);
            Assert.Equal(button.IdentityKey, path[^1].IdentityKey);
        }
        finally
        {
            if (started)
            {
                foreach (var process in Process.GetProcessesByName(CalculatorProcess))
                {
                    process.Kill();
                    process.Dispose();
                }
            }
        }
    }

    private static async Task<(LocatedElement Frame, LocatedElement Content)?> FindCalculatorContentAsync(UiaDriver driver)
    {
        var root = await driver.GetRootAsync(cancellationToken: Ct);
        var windows = await driver.GetChildrenAsync(root.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
        foreach (var frame in windows.Where(w => w.Info.ClassName == "ApplicationFrameWindow"))
        {
            var children = await driver.GetChildrenAsync(frame.NativeElement, UiaTreeView.Control, cancellationToken: Ct);
            var content = children.FirstOrDefault(c =>
                c.Info.ClassName == "Windows.UI.Core.CoreWindow" &&
                string.Equals(c.Info.ProcessName, CalculatorProcess + ".exe", StringComparison.OrdinalIgnoreCase));
            if (content is not null &&
                (await driver.GetChildrenAsync(content.NativeElement, UiaTreeView.Control, cancellationToken: Ct)).Count > 0)
            {
                return (frame, content);
            }
        }

        return null;
    }

    private static async Task<LocatedElement?> FindFirstAsync(UiaDriver driver, LocatedElement start, Func<LocatedElement, bool> match, int maxDepth)
    {
        var level = new List<LocatedElement> { start };
        for (var depth = 0; depth <= maxDepth && level.Count > 0; depth++)
        {
            var next = new List<LocatedElement>();
            foreach (var element in level)
            {
                if (match(element))
                {
                    return element;
                }

                next.AddRange(await driver.GetChildrenAsync(element.NativeElement, UiaTreeView.Control, cancellationToken: Ct));
            }

            level = next;
        }

        return null;
    }
}
