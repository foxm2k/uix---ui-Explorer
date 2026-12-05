using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// S5 end to end: the real <c>Uix.Inspector.exe</c> (WPF + WebView2 + built frontend) connects through the postMessage
/// bridge to a daemon RPC host, shows <c>system.hello</c>, reports a lost daemon and reconnects on its own. The page
/// content is read through UI Automation (WebView2 exposes the DOM as UIA elements).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed partial class InspectorDesktopTests
{
    /// <summary>First point of a coarse grid inside <paramref name="bounds"/> whose top-level window belongs to <paramref name="owns"/>.</summary>
    private static System.Drawing.Point? VisiblePointOf(System.Drawing.Rectangle bounds, Func<int, bool> owns)
    {
        for (var fy = 0.5; fy < 0.95; fy += 0.1)
        {
            for (var fx = 0.5; fx < 0.95; fx += 0.1)
            {
                foreach (var (x, y) in new[] { (fx, fy), (1 - fx, fy), (fx, 1 - fy), (1 - fx, 1 - fy) })
                {
                    var point = new System.Drawing.Point(bounds.X + (int)(bounds.Width * x), bounds.Y + (int)(bounds.Height * y));
                    var pid = Uix.Platform.Windows.WindowProbe.ProcessIdAt(point.X, point.Y);
                    if (pid != 0 && owns(pid))
                    {
                        return point;
                    }
                }
            }
        }

        return null;
    }

    private static string InspectorExe => Path.Combine(RepoPaths.Root, "artifacts", "bin", "Uix.Inspector", RepoPaths.Pivot, "Uix.Inspector.exe");

    /// <summary>Default pipe, no daemon running: the Inspector starts the real <c>uix.exe</c> from the build output.</summary>
    [Fact]
    public async Task Inspector_auto_starts_the_real_daemon()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        StopRealDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "daemon started by the Inspector", "auto-start note", TimeSpan.FromSeconds(30));
            await WaitForTextAsync(window, "Connected", "status");
            await WaitForTextAsync(window, "uia", "driver from the real daemon");
            await WaitForTextAsync(window, "generator", "capability from the real daemon");
            Assert.Equal(0, RunUix("status"));

            // The page's UIA elements belong to the WebView2 browser process (a direct child of the Inspector), which the
            // shell reports in hostProcessIds: a pick there is treated as "clicked into the Inspector" (cancel).
            // The window is not necessarily in front (other windows of the user may cover parts of it): probe a point where
            // Win32 sees the Inspector or its WebView2 child.
            var bounds = window.BoundingRectangle;
            var center = VisiblePointOf(bounds, p => p == process.Id || ParentProcessId(p) == process.Id);
            if (center is null)
            {
                Assert.Skip("The Inspector window is completely covered by other windows.");
            }

            var hit = RunUixWithOutput("at", center.Value.X.ToString(CultureInfo.InvariantCulture), center.Value.Y.ToString(CultureInfo.InvariantCulture), "--json");
            Assert.Equal(0, hit.Exit);
            var pid = JsonDocument.Parse(hit.Out).RootElement.GetProperty("node").GetProperty("pid").GetInt32();
            using var owner = Process.GetProcessById(pid);
            var parent = ParentProcessId(pid);
            Assert.True(
                pid == process.Id || (owner.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) && parent == process.Id),
                $"element inside the Inspector belongs to {owner.ProcessName} ({pid}, parent {parent}), not to the shell or its WebView2 browser process");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            StopRealDaemon();
        }
    }

    [Fact]
    public async Task Inspector_connects_shows_hello_and_reconnects_after_a_daemon_restart()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        var daemon = new TestDaemon();
        var pipe = daemon.PipeName;
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", pipe, "--no-autostart"]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            Assert.Equal("Uix Inspector", window.Title);

            await WaitForTextAsync(window, "9.9.9-test", "server version from system.hello");
            await WaitForTextAsync(window, "Connected", "status");
            await WaitForTextAsync(window, "WebView2 bridge", "bridge kind");
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 1, because: "the page holds one pipe");

            // Daemon goes away: the page shows it and retries without starting a daemon (--no-autostart anyway).
            await daemon.DisposeAsync();
            await WaitForTextAsync(window, "Disconnected", "status after the daemon stopped");

            // Daemon is back on the same pipe: the automatic retry reconnects.
            daemon = new TestDaemon(pipe);
            await WaitForTextAsync(window, "Connected", "status after the daemon came back", TimeSpan.FromSeconds(20));
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 1, because: "reconnected through a new pipe");

            // Closing the window closes the pipe.
            process.CloseMainWindow();
            await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10));
            await Wait.UntilAsync(() => daemon.Server.ConnectedClients == 0, because: "the Inspector's pipe must close with the window");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await daemon.DisposeAsync();
        }
    }

    /// <summary>
    /// S6 end to end: tree, Pick button, hover status, picked → path revealed, properties, selector preview, Highlight,
    /// cancel. The daemon's picker runs on a fake platform (no global hooks); only the Inspector window is operated, via UIA.
    /// </summary>
    [Fact]
    public async Task Pick_flow_reveals_the_element_with_properties_and_selector()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root from tree.roots", substring: true);
            Assert.Equal(0, daemon.Elements.Calls.Count(c => c.Method == "children")); // lazy: nothing expanded yet

            // Pick: the page calls picker.start; the fake platform then plays the mouse.
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start from the Pick button");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status from picker.hover");

            // S8: F2 pauses the picker; the status bar shows the countdown, then the hover status returns.
            daemon.Platform.Input.PressF2();
            await WaitForTextAsync(window, "Paused (F2)", "pause status from picker.paused", substring: true);
            await WaitForTextAsync(window, "button · Element 1", "hover status after the pause", TimeSpan.FromSeconds(8));
            daemon.Platform.Input.Click(5, 150);

            // picked: path expanded, element selected, properties loaded, selector shown.
            await WaitForEditorTextAsync(window, "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\"]");
            await WaitForTextAsync(window, "unique", "uniqueness badge");
            await WaitForTextAsync(window, "Fake App", "window row of the revealed path", substring: true);
            await WaitForTextAsync(window, "AutomationId", "property panel");
            await WaitForTextAsync(window, "Invoke", "patterns");
            Assert.Contains(daemon.Elements.Calls, c => c.Method == "properties" && c.ElementId == "e:101");
            Assert.Contains(daemon.Elements.Calls, c => c.Method == "children" && c.ElementId == FakeElementService.WindowId);
            Assert.False(daemon.Server.Picker.IsActive);

            // Highlight the selected (picked) element.
            Invoke(await WaitForButtonAsync(window, "Highlight"));
            await WaitForTextAsync(window, "Highlighted button · Element 1.", "highlight confirmation");

            // A second pick, cancelled from the page.
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "second picker.start");
            Invoke(await WaitForButtonAsync(window, "Cancel pick"));
            await WaitForTextAsync(window, "Pick cancelled.", "cancel message");
            await Wait.UntilAsync(() => !daemon.Server.Picker.IsActive && daemon.Platform.Input!.Stopped, because: "the picker must end");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>
    /// S10: with the <c>screenshot</c> capability the details pane shows a preview of the picked element (an
    /// <c>img</c> with a <c>data:</c> URL under the unchanged build CSP); without it the panel is absent.
    /// </summary>
    [Fact]
    public async Task Screenshot_preview_shows_the_picked_element()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon(screenshots: true);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Select an element to see it as it appears on screen.", "empty screenshot panel");

            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start from the Pick button");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status from picker.hover");
            daemon.Platform.Input.Click(5, 150);

            var preview = await WaitForAsync(
                () => window.FindFirstDescendant(cf => cf.ByAutomationId("screenshot-preview")), TimeSpan.FromSeconds(15), "screenshot preview image");
            Assert.Equal("Screenshot of the element (0,100 80x100)", preview.Name);
            Assert.Contains(daemon.Screen.Captures, c => c.Area == new Uix.Platform.Windows.ScreenRect(0, 100, 80, 100) && c.MaxDimension == 480);
            Assert.True(preview.BoundingRectangle.Width > 0, "the image must be rendered (CSP must allow the data: URL)");

            // Refresh captures again.
            var before = daemon.Screen.Captures.Count;
            Invoke(await WaitForButtonAsync(window, "Refresh screenshot"));
            await Wait.UntilAsync(() => daemon.Screen.Captures.Count > before, TimeSpan.FromSeconds(10), "refresh captures again");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>
    /// S7 end to end: a pick fills the CodeMirror editor and the attribute panel with the generated selector (AK7), the
    /// automatic validation shows matches per segment, panel toggles rewrite the text through <c>selector.build</c>
    /// (<c>&gt;</c> becomes <c>&gt;&gt;</c> when the window segment is dropped), Validate and the match list work, an edit
    /// decouples the panel and Relink maps it back, "Generate selector" works for the tree selection. Only the Inspector
    /// window is operated, via UIA patterns (Invoke, Toggle, Value); the daemon's picker runs on the fake platform.
    /// </summary>
    [Fact]
    public async Task Selector_editor_and_attribute_panel_follow_the_pick()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root", substring: true);

            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status");
            daemon.Platform.Input.Click(5, 150);

            // AK7: editor and panel show exactly the generated selector; the automatic validation follows.
            const string generated = "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\"]";
            await WaitForEditorTextAsync(window, generated);
            await WaitForTextAsync(window, "in sync", "panel sync badge");
            await WaitForTextAsync(window, "1 match", "automatic validation", substring: true);
            await WaitForTextAsync(window, "button[aid=\"el1\"]", "segment row of the validation");
            Assert.True(Checkbox(window, "Use aid").IsChecked);
            Assert.False(Checkbox(window, "Use name").IsChecked);

            // Panel → text: toggling attributes and the window segment rebuilds the text.
            Checkbox(window, "Use name").Toggle();
            await WaitForEditorTextAsync(window, "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el1\", name=\"Element 1\"]");
            Checkbox(window, "Use aid").Toggle();
            await WaitForEditorTextAsync(window, "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[name=\"Element 1\"]");
            Checkbox(window, "Use segment 1 (window)").Toggle();
            await WaitForEditorTextAsync(window, ">> button[name=\"Element 1\"]");

            // Validate (button, with highlight): only this run is labelled "highlighted"; the window segment is gone.
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "highlighted", "label of the Validate run");
            await WaitForTextAsync(window, "1 match", "validation summary", substring: true);
            Assert.Null(window.FindFirstDescendant(cf => cf.ByName("window[aid=\"FakeWindow\", process=\"fake.exe\"]")));
            Invoke(await WaitForButtonAsync(window, "Highlight all"));
            await WaitForTextAsync(window, "Highlighted 1 match.", "highlight of the matches");

            // A match in the tree: tree.ancestors of the match (daemon: path of e:101).
            var paths = daemon.Elements.Calls.Count(c => c.Method == "path" && c.ElementId == "e:101");
            Invoke(await WaitForButtonAsync(window, "Show button · Element 1 in the tree"));
            await Wait.UntilAsync(() => daemon.Elements.Calls.Count(c => c.Method == "path" && c.ElementId == "e:101") > paths,
                because: "Show in the tree asks for the match's ancestors");

            // A free edit decouples the panel; Relink maps the text back onto the element (selector.model).
            var editor = EditorElement(window);
            Assert.True(editor.Patterns.Value.IsSupported, "the CodeMirror content should support the UIA Value pattern");
            // Focus first: in the editor's shadow root, Chromium applies a UIA SetValue only to the focused contenteditable.
            editor.Focus();
            editor.Patterns.Value.Pattern.SetValue("window >> button[name^=\"Element\"]");
            await WaitForTextAsync(window, "out of sync", "panel decoupled after the edit");
            Invoke(await WaitForButtonAsync(window, "Relink"));
            await WaitForTextAsync(window, "in sync", "panel after relink");
            Assert.True(Checkbox(window, "Use name").IsChecked);
            Assert.False(Checkbox(window, "Use aid").IsChecked);

            // "Generate selector" for the tree selection (the picked element) restores the generated selector.
            var resolves = daemon.Elements.Calls.Count(c => c.Method == "resolve" && c.ElementId == "e:101");
            Invoke(await WaitForButtonAsync(window, "Generate selector"));
            await WaitForEditorTextAsync(window, generated);
            Assert.True(daemon.Elements.Calls.Count(c => c.Method == "resolve" && c.ElementId == "e:101") > resolves, "selector.generate resolves the element");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>
    /// S11: the attribute panel offers <c>~=</c> (capability <c>fuzzy</c>) with a threshold field; operator and threshold
    /// rewrite the text through <c>selector.build</c>, switching back removes the threshold, and the fuzzy selector
    /// validates. Only the Inspector window is operated via UIA (selection, value patterns).
    /// </summary>
    [Fact]
    public async Task Fuzzy_operator_and_threshold_in_the_attribute_panel()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root", substring: true);
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status");
            daemon.Platform.Input.Click(5, 150);
            const string window1 = "window[aid=\"FakeWindow\", process=\"fake.exe\"] > ";
            await WaitForEditorTextAsync(window, window1 + "button[aid=\"el1\"]");
            await WaitForTextAsync(window, "in sync", "panel sync badge");

            // ~= for the name: no threshold field before, the default (none) after switching.
            Assert.Null(window.FindFirstDescendant(cf => cf.ByName("Threshold for name")));
            SelectOperator(window, "name", "~=");
            await WaitForEditorTextAsync(window, window1 + "button[aid=\"el1\", name~=\"Element 1\"]");
            var threshold = await WaitForAsync(() => window.FindFirstDescendant(cf => cf.ByName("Threshold for name")), TimeSpan.FromSeconds(10), "threshold field");

            // A threshold goes into the text (canonical: shortest number); validation of the fuzzy selector works.
            SetNumber(threshold, 0.65);
            await WaitForEditorTextAsync(window, window1 + "button[aid=\"el1\", name~=\"Element 1\" 0.65]");
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "button[aid=\"el1\", name~=\"Element 1\" 0.65]", "segment row of the fuzzy validation");
            await WaitForTextAsync(window, "1 match", "validation of the fuzzy selector", substring: true);

            // Back to '=': the threshold disappears from text and panel.
            SelectOperator(window, "name", "=");
            await WaitForEditorTextAsync(window, window1 + "button[aid=\"el1\", name=\"Element 1\"]");
            await Wait.UntilAsync(() => window.FindFirstDescendant(cf => cf.ByName("Threshold for name")) is null,
                TimeSpan.FromSeconds(10), "threshold field removed");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>
    /// S12b (AK-A2): "Pick anchor" on the picked element's segment runs the picker in anchor mode (status line), the
    /// picked element becomes an anchor through <c>selector.anchor</c> and the text is rebuilt; the validation shows the
    /// anchor count. Relation and checkbox rewrite the text, Remove drops the anchor; Esc and picking the element itself
    /// leave the selector unchanged. Only the Inspector window is operated via UIA; the picker runs on the fake platform
    /// (buttons stacked vertically, 100 px each).
    /// </summary>
    [Fact]
    public async Task Pick_anchor_adds_a_spatial_anchor_and_validates()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon();
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root", substring: true);

            // The target: button 2.
            Invoke(await WaitForButtonAsync(window, "Pick"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start");
            daemon.Platform.Input!.Move(5, 250);
            await WaitForTextAsync(window, "button · Element 2", "hover status");
            daemon.Platform.Input.Click(5, 250);
            const string target = "window[aid=\"FakeWindow\", process=\"fake.exe\"] > button[aid=\"el2\"]";
            await WaitForEditorTextAsync(window, target);
            await WaitForTextAsync(window, "in sync", "panel sync badge");
            await WaitForTextAsync(window, "No anchors.", "empty anchor section (capability spatial)", substring: true);

            // Pick anchor: anchor mode in the status line, the picked button 1 becomes ':below' (button 2 is under it).
            Invoke(await WaitForButtonAsync(window, "Pick anchor"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start for the anchor");
            await WaitForTextAsync(window, "Picking anchor for button · Element 2", "anchor mode in the status line");
            daemon.Platform.Input!.Move(5, 150);
            await WaitForTextAsync(window, "button · Element 1", "hover status while picking the anchor");
            var stopwatch = Stopwatch.StartNew();
            daemon.Platform.Input.Click(5, 150);
            const string anchored = target + ":below(button[aid=\"el1\"])";
            await WaitForEditorTextAsync(window, anchored);
            stopwatch.Stop();
            await WaitForTextAsync(window, "Anchor button · Element 1 added.", "anchor outcome");
            await WaitForTextAsync(window, "anchor 1: button[aid=\"el1\"] → 1", "anchor count of the validation");
            await WaitForTextAsync(window, "1 match", "validation with the anchor", substring: true);
            Assert.False(daemon.Server.Picker.IsActive);
            Assert.True(stopwatch.ElapsedMilliseconds < 10_000, $"anchor text after {stopwatch.ElapsedMilliseconds} ms");

            // Panel edits: relation, checkbox, remove – each rewrites the text through selector.build.
            SelectOption(window, "Relation of anchor 1", ":above");
            await WaitForEditorTextAsync(window, target + ":above(button[aid=\"el1\"])");
            await WaitForTextAsync(window, "0 matches", "button 2 is not above button 1", substring: true);
            SelectOption(window, "Relation of anchor 1", ":below");
            await WaitForEditorTextAsync(window, anchored);
            Checkbox(window, "Use anchor 1").Toggle();
            await WaitForEditorTextAsync(window, target);
            Checkbox(window, "Use anchor 1").Toggle();
            await WaitForEditorTextAsync(window, anchored);
            Invoke(await WaitForButtonAsync(window, "Remove anchor 1"));
            await WaitForEditorTextAsync(window, target);
            await WaitForTextAsync(window, "No anchors.", "anchor removed", substring: true);

            // Esc while picking the anchor: nothing changes.
            Invoke(await WaitForButtonAsync(window, "Pick anchor"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start for the anchor (Esc)");
            await WaitForTextAsync(window, "Picking anchor for button · Element 2", "anchor mode before Esc");
            daemon.Platform.Input!.Escape();
            await WaitForTextAsync(window, "Anchor pick cancelled (Esc). The selector is unchanged.", "Esc message");
            Assert.Equal(target, EditorTextNormalized(window));

            // The element itself as anchor: the daemon refuses, the panel explains, the text stays.
            Invoke(await WaitForButtonAsync(window, "Pick anchor"));
            await Wait.UntilAsync(() => daemon.Server.Picker.IsActive, TimeSpan.FromSeconds(10), "picker.start for the anchor (error)");
            daemon.Platform.Input!.Move(5, 250);
            await WaitForTextAsync(window, "button · Element 2", "hover over the target itself");
            daemon.Platform.Input.Click(5, 250);
            await WaitForTextAsync(window, "The anchor button · Element 2 could not be added", "failed anchor", substring: true);
            Assert.Equal(target, EditorTextNormalized(window));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>
    /// AK-X1 in the Inspector (S18): the real <c>Uix.Inspector.exe</c> with the real daemon (auto-started) and the MSAA
    /// TestApp – driver status, a <c>msaa::</c> selector validated and shown in the tree with its tech badge, "Inspect with
    /// msaa" at the UIA window (an attach point with <c>alternateTechs</c>), the generated cross-tech selector, and the
    /// presence operator <c>exists</c> on an <c>attr.*</c> key in the attribute panel (without a value field).
    /// </summary>
    [Fact]
    public async Task Multi_tech_inspect_with_badges_and_exists_against_the_MSAA_TestApp()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        StopRealDaemon();
        using var app = TestAppSession.Launch(TestAppKind.Msaa);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        const string Window = "window[name=\"Uix MSAA TestApp\"]";
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Connected", "status", TimeSpan.FromSeconds(30));
            await WaitForTextAsync(window, "msaa", "driver status chip of the real daemon");

            // A msaa:: selector: validated, shown in the tree with its tech badge.
            await SetEditorTextAsync(window, Window + " > msaa::push-button[attr.id=\"save\"]");
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "1 match", "validation of the msaa selector", substring: true);
            Invoke(await WaitForButtonAsync(window, "Show msaa · push-button · Speichern in the tree"));
            // The tree also lists the UIA button of UIA's own MSAA proxy ("button Speichern #save"); the msaa row has the badge.
            await WaitForAsync(
                () => window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.TreeItem))
                    .FirstOrDefault(r => r.Name.Contains("push-button Speichern", StringComparison.Ordinal) && HasText(r, "msaa")),
                TimeSpan.FromSeconds(20), "tree row of the msaa button with its msaa badge");

            // Generate for the tree selection: one tech switch; the panel shows attr.* keys of IA2.
            Invoke(await WaitForButtonAsync(window, "Generate selector"));
            await WaitForEditorTextAsync(window, "window[class=\"UixMsaaTestApp\", process=\"Uix.TestApp.Msaa.exe\"] > msaa::push-button[attr.id=\"save\"]");
            await WaitForTextAsync(window, "in sync", "panel sync badge");
            Assert.True(Checkbox(window, "Use attr.id").IsChecked);
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByName("Use segment 2 (msaa::push-button)")));

            // exists: no value field, the text becomes a presence filter (selector.build) and still matches.
            SelectOperator(window, "attr.id", "exists");
            await WaitForEditorTextAsync(window, "window[class=\"UixMsaaTestApp\", process=\"Uix.TestApp.Msaa.exe\"] > msaa::push-button[attr.id]");
            await WaitForTextAsync(window, "present (any value)", "exists without a value field");
            Assert.Null(window.FindFirstDescendant(cf => cf.ByName("Value of attr.id")));
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "1 match", "validation of the presence filter", substring: true);

            // Inspect with msaa at the UIA window (an attach point): the msaa element at its centre, with a generated selector.
            await SetEditorTextAsync(window, Window);
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "1 match", "validation of the window", substring: true);
            Invoke(await WaitForButtonAsync(window, "Show window · Uix MSAA TestApp in the tree"));
            Invoke(await WaitForButtonAsync(window, "Inspect with msaa"));
            await WaitForTextAsync(window, "Inspecting msaa · ", "notice of Inspect with", substring: true);
            var inspected = await WaitForAsync(() => EditorTextNormalized(window) is { } t && t.Contains(" msaa::", StringComparison.Ordinal) ? t : null,
                TimeSpan.FromSeconds(20), "generated msaa selector after Inspect with");
            Assert.StartsWith("window[", inspected, StringComparison.Ordinal);
            Invoke(await WaitForButtonAsync(window, "Validate"));
            await WaitForTextAsync(window, "1 match", "validation of the inspected element's selector", substring: true);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            StopRealDaemon();
        }
    }

    private static async Task SetEditorTextAsync(Window window, string text)
    {
        var editor = EditorElement(window);
        // Focus first: in the editor's shadow root, Chromium applies a UIA SetValue only to the focused contenteditable.
        editor.Focus();
        editor.Patterns.Value.Pattern.SetValue(text);
        await WaitForEditorTextAsync(window, text);
    }

    /// <summary>The element's own name or one of its descendants has exactly <paramref name="text"/> (a badge span).</summary>
    private static bool HasText(AutomationElement element, string text) =>
        element.Name.Split(' ').Contains(text) || element.FindFirstDescendant(cf => cf.ByName(text)) is not null;

    /// <summary>Selects an option of the panel's operator <c>&lt;select&gt;</c> through UIA (expand, select the item).</summary>
    private static void SelectOperator(Window window, string key, string symbol) => SelectOption(window, $"Operator for {key}", symbol);

    /// <summary>Selects an option of a <c>&lt;select&gt;</c> (by its accessible name) through UIA.</summary>
    /// <remarks>
    /// Chromium occasionally drops a UIA selection of a <c>&lt;select&gt;</c> (no <c>change</c> in the page, the value stays): the
    /// helper checks the combo's value and selects again (up to three attempts), so the caller's wait sees the effect.
    /// </remarks>
    private static void SelectOption(Window window, string name, string option)
    {
        for (var attempt = 1; ; attempt++)
        {
            var combo = (window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ComboBox).And(cf.ByName(name)))
                         ?? throw new InvalidOperationException($"select '{name}' not found")).AsComboBox();
            combo.Select(option);
            combo.Collapse();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                if (SelectedOption(window, name) == option)
                {
                    return;
                }

                Thread.Sleep(100);
            }

            if (attempt == 3)
            {
                return; // the caller's own wait reports what is missing
            }
        }
    }

    private static string? SelectedOption(Window window, string name)
    {
        var combo = window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ComboBox).And(cf.ByName(name)));
        if (combo is null)
        {
            return null;
        }

        return combo.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault
               ?? combo.AsComboBox().SelectedItem?.Name;
    }

    /// <summary>Sets an <c>&lt;input type="number"&gt;</c> through UIA (Value pattern, else RangeValue).</summary>
    private static void SetNumber(AutomationElement input, double value)
    {
        input.Focus();
        if (input.Patterns.Value.TryGetPattern(out var text) && !text.IsReadOnly.ValueOrDefault)
        {
            text.SetValue(value.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            input.Patterns.RangeValue.Pattern.SetValue(value);
        }
    }

    private static AutomationElement EditorElement(Window window) =>
        window.FindFirstDescendant(cf => cf.ByAutomationId("selector-editor")) ?? throw new InvalidOperationException("selector editor not found");

    private static string EditorText(Window window)
    {
        var editor = EditorElement(window);
        if (editor.Patterns.Value.TryGetPattern(out var value))
        {
            return value.Value.Value;
        }

        return editor.Patterns.Text.Pattern.DocumentRange.GetText(-1);
    }

    private static string EditorTextNormalized(Window window) =>
        EditorText(window).Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);

    private static async Task WaitForEditorTextAsync(Window window, string expected)
    {
        var last = "";
        try
        {
            await WaitForAsync(() =>
            {
                last = EditorTextNormalized(window);
                return last == expected ? last : null;
            }, TimeSpan.FromSeconds(20), $"editor text '{expected}'");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{ex.Message} Last editor text: '{last}'.");
        }
    }

    private static FlaUI.Core.AutomationElements.CheckBox Checkbox(Window window, string name) =>
        (window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.CheckBox).And(cf.ByName(name)))
         ?? throw new InvalidOperationException($"checkbox '{name}' not found")).AsCheckBox();

    /// <summary>Parent process id via CIM (no P/Invoke in tests): the WebView2 browser process is a direct child of the shell.</summary>
    private static int ParentProcessId(int pid)
    {
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", $"(Get-CimInstance Win32_Process -Filter 'ProcessId={pid}').ParentProcessId"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        var output = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit(TimeSpan.FromSeconds(30));
        return int.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) ? parent : -1;
    }

    private static void Invoke(AutomationElement button) => button.Patterns.Invoke.Pattern.Invoke();

    private static Task<AutomationElement> WaitForButtonAsync(Window window, string name) =>
        WaitForAsync(
            () => window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button).And(cf.ByName(name))),
            TimeSpan.FromSeconds(20),
            $"button '{name}'");

    private static void StopRealDaemon()
    {
        RunUix("stop");
        var deadline = Stopwatch.StartNew();
        while (RunUix("status") == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(100);
        }
    }

    private static int RunUix(params string[] args) => RunUixWithOutput(args).Exit;

    private static (int Exit, string Out) RunUixWithOutput(params string[] args)
    {
        using var uix = Process.Start(new ProcessStartInfo(RepoPaths.UixExe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var stdout = uix.StandardOutput.ReadToEndAsync();
        _ = uix.StandardError.ReadToEndAsync();
        if (!uix.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            uix.Kill();
            Assert.Fail($"uix {string.Join(' ', args)} did not exit");
        }

        return (uix.ExitCode, stdout.Result);
    }

    private static Window? FindWindow(UIA3Automation automation, int processId) =>
        automation.GetDesktop()
            .FindAllChildren(cf => cf.ByProcessId(processId))
            .Select(e => e.AsWindow())
            .FirstOrDefault(w => w.Title.StartsWith("Uix Inspector", StringComparison.Ordinal));

    private static Task WaitForTextAsync(Window window, string text, string what, TimeSpan? timeout = null, bool substring = false) =>
        WaitForAsync(
            () => window.FindFirstDescendant(cf => substring
                ? cf.ByName(text, FlaUI.Core.Definitions.PropertyConditionFlags.MatchSubstring)
                : cf.ByName(text)),
            timeout ?? TimeSpan.FromSeconds(20),
            $"{what} ('{text}')");

    private static async Task<T> WaitForAsync<T>(Func<T?> probe, TimeSpan timeout, string what)
        where T : class
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (probe() is { } found)
                {
                    return found;
                }
            }
            catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException)
            {
                // The WebView's accessibility tree is rebuilt while the page renders; try again.
            }

            if (sw.Elapsed > timeout)
            {
                Assert.Fail($"{what} did not appear within {timeout.TotalSeconds:0}s.");
            }

            await Task.Delay(200);
        }
    }
}
