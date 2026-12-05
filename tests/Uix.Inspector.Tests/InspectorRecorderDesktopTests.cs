using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// S27 (SPEC-PHASE5 §6.7, AK-R5): the recorder view of the real <c>Uix.Inspector.exe</c> against the RPC host with fake hooks: Start,
/// steps arriving live with their selectors, Pick locked while recording, Validate of a step, live export in Python and C#,
/// deleting a step, Stop. Only the Inspector window is operated, via UIA patterns.
/// </summary>
public sealed partial class InspectorDesktopTests
{
    [Fact]
    public async Task Recorder_records_steps_live_and_exports_code()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        await using var daemon = new TestDaemon(recorder: true);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.PipeName]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Desktop 1", "tree root from tree.roots", substring: true);

            Invoke(await WaitForButtonAsync(window, "Start recording"));
            await Wait.UntilAsync(() => daemon.Server.Recorder.IsActive && daemon.Hooks.HooksInstalled, TimeSpan.FromSeconds(10), "recorder.start from the button");
            await WaitForTextAsync(window, "● REC", "recording badge");
            Assert.False((await WaitForButtonAsync(window, "Pick")).IsEnabled);

            // The user clicks two buttons of the fake app (hooks are fake, the RPC host and selector generator are real).
            daemon.Hooks.Click(40, 150);
            daemon.Hooks.Click(40, 250, afterMs: 700);
            var second = await WaitForAsync(() => StepSelector(window, 2, "el2"), TimeSpan.FromSeconds(20), "selector of step 2");
            Assert.Contains("button[aid=\"el2\"]", second.Patterns.Value.Pattern.Value.Value, StringComparison.Ordinal);
            await WaitForTextAsync(window, "client.click(", "Python export", substring: true);

            Invoke(await WaitForButtonAsync(window, "Validate step 1"));
            // Chromium merges the texts of a step entry into the list item's name.
            await WaitForTextAsync(window, "exactly one match", "validation of step 1", substring: true);

            var csharp = await WaitForAsync(
                () => window.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.TabItem).And(cf.ByName("C#"))),
                TimeSpan.FromSeconds(10), "tab 'C#'");
            if (csharp.Patterns.Invoke.PatternOrDefault is { } invoke)
            {
                invoke.Invoke();
            }
            else
            {
                csharp.Patterns.SelectionItem.Pattern.Select();
            }

            await WaitForTextAsync(window, "ClickAsync(", "C# export", substring: true);

            Invoke(await WaitForButtonAsync(window, "Delete step 1"));
            await WaitForAsync(() => StepSelector(window, 2, "el2") is null ? window : null, TimeSpan.FromSeconds(10), "step 2 gone after deleting step 1");
            Assert.NotNull(StepSelector(window, 1, "el2"));

            Invoke(await WaitForButtonAsync(window, "Stop"));
            await WaitForTextAsync(window, "Recording stopped: 1 step.", "stop notice");
            await Wait.UntilAsync(() => !daemon.Server.Recorder.IsActive && !daemon.Hooks.HooksInstalled, TimeSpan.FromSeconds(10), "recording ended");
            Assert.True((await WaitForButtonAsync(window, "Pick")).IsEnabled);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static AutomationElement? StepSelector(Window window, int step, string contains) =>
        window.FindFirstDescendant(cf => cf.ByName($"Selector of step {step}")) is { } edit
        && edit.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault is { } value && value.Contains(contains, StringComparison.Ordinal)
            ? edit
            : null;
}
