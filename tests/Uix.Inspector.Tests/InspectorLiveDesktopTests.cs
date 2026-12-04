using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// S24 (SPEC-PHASE5 §3.6, AK-E4): "Live refresh" of the real <c>Uix.Inspector.exe</c> against a real private read-only daemon and the
/// WPF TestApp in <c>--live</c> mode: a new list entry appears in the tree while the selection stays, a removed selected entry moves
/// the selection to its parent and the details say "removed". Only the Inspector window is operated, via UIA patterns.
/// </summary>
public sealed partial class InspectorDesktopTests
{
    [Fact]
    public async Task Live_refresh_updates_the_tree_and_keeps_the_selection()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        var directory = NewTempDirectory();
        using var app = LiveTestApp.Launch(extraArguments: "--title \"Uix Live Inspector\"");
        using var daemon = await PrivateDaemon.StartAsync(directory, actions: false);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.Pipe]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Connected", "status", TimeSpan.FromSeconds(30));
            Assert.True(await WaitForAsync(() => Checkbox(window, "Live refresh"), TimeSpan.FromSeconds(10), "Live refresh switch") is { IsChecked: true });

            await SetEditorTextAsync(window, "window[name=\"Uix Live Inspector\"] >> listitem[name=\"Eintrag 2\"]");
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "1 match", "validation of the list entry", substring: true);
            Invoke(await WaitForButtonAsync(window, "Show listitem · Eintrag 2 in the tree"));
            await WaitForAsync(() => SelectedRow(window, "Eintrag 2"), TimeSpan.FromSeconds(20), "selected row of Eintrag 2");

            // A new entry: its row appears without Refresh, the selection stays.
            await app.CommandAsync("add Eintrag 4");
            await WaitForAsync(() => Row(window, "Eintrag 4"), TimeSpan.FromSeconds(5), "row of the new entry");
            Assert.NotNull(SelectedRow(window, "Eintrag 2"));

            // The selected entry disappears: the selection moves to the list, the details say "removed".
            await app.CommandAsync("remove Eintrag 2");
            await WaitForTextAsync(window, "removed: listitem · Eintrag 2 no longer exists in the application.", "removed note", substring: true);
            await WaitForAsync(() => SelectedRow(window, "LiveList"), TimeSpan.FromSeconds(5), "selection on the list");
            Assert.Null(Row(window, "Eintrag 2"));
        }
        finally
        {
            KillTree(process);
            TryDelete(directory);
        }
    }

    private static AutomationElement? Row(Window window, string text) =>
        window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.TreeItem))
            .FirstOrDefault(r => SafeName(r).Contains(text, StringComparison.Ordinal));

    private static AutomationElement? SelectedRow(Window window, string text) =>
        window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.TreeItem))
            .FirstOrDefault(r => SafeName(r).Contains(text, StringComparison.Ordinal) && r.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true);
}
