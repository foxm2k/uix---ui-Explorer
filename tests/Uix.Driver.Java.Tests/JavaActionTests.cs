using System.Diagnostics;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Driver.Java.Actions;
using Uix.Driver.Java.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Driver.Java.Tests;

/// <summary>
/// S21b: Java actions against <see cref="FakeJab"/> (no desktop): the localized default action, text, selection and focus on the call
/// thread, a blocking action (modal dialog) → <c>dispatched</c> with the bridge busy until it returns (AK-J3), password text that is
/// never read (AK-G3), state reads without a single mutating call (AK-G1), and strict reference accounting in every path
/// (invariant 15: <see cref="JavaTestFixture.AssertClean"/>).
/// </summary>
public sealed class JavaActionTests
{
    private static CancellationToken Ct => JavaTestFixture.Ct;

    [Fact]
    public async Task Click_and_invoke_run_the_first_localized_action_on_the_call_thread()
    {
        using var java = new JavaTestFixture();
        var tief = java.Root.Find("Tief");
        tief.Actions = ["Klicken", "Umschalten"];
        var clicks = 0;
        tief.OnAction = _ => Interlocked.Increment(ref clicks);
        var executor = Executor(java);
        var node = await java.SingleAsync("push-button[name=\"Tief\"]");

        var state = await new JavaActionableDriver(java.Driver).ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Click }, Ct);
        Assert.Equal((JavaActionableDriver.DoAction, true), (state.SemanticMethod, state.SemanticMayBlock));
        var result = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Plan(JavaActionableDriver.DoAction), Ct);
        Assert.False(result.Dispatched);
        await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Invoke }, Plan(JavaActionableDriver.DoAction), Ct);
        Assert.Equal(2, clicks);
        Assert.All(java.Jab.ActionCalls, c => Assert.EndsWith(" Klicken", c, StringComparison.Ordinal));
        java.AssertClean();
    }

    /// <summary>AK-J3: an action that opens a modal dialog does not return; it is dispatched, the bridge is busy until it returns.</summary>
    [Fact]
    public async Task A_blocking_action_is_dispatched_and_the_bridge_is_usable_once_it_returns()
    {
        using var java = new JavaTestFixture();
        var tief = java.Root.Find("Tief");
        using var gate = new ManualResetEventSlim(false);
        tief.ActionGate = gate;
        var executor = Executor(java);
        var node = await java.SingleAsync("push-button[name=\"Tief\"]");

        var watch = Stopwatch.StartNew();
        var result = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Plan(JavaActionableDriver.DoAction) with { MayBlock = true }, Ct);
        Assert.True(result.Dispatched);
        Assert.Equal([JavaActionExecutor.TargetBusy], result.Warnings);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2));

        // Busy (after the call budget): single calls fail at once, searches report the window as skipped, no second action is sent.
        await Wait.UntilAsync(() => java.Driver.Bridge?.Busy is not null, TimeSpan.FromSeconds(5), "bridge busy");
        watch.Restart();
        await Assert.ThrowsAsync<TimeoutException>(() => java.Driver.DescribeAsync(node.Handle, Ct));
        var found = await java.Driver.FindAsync(java.Driver.Root, JavaTestFixture.Segment("*"), Uix.Core.Selectors.Combinator.Descendant, Ct);
        Assert.Contains(found.Skipped, s => s.StartsWith("java: Java Access Bridge busy", StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<TimeoutException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Plan(JavaActionableDriver.DoAction), Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"a busy bridge took {watch.ElapsedMilliseconds} ms");
        Assert.Single(java.Jab.ActionCalls);

        // The dialog closes: the call returns, the bridge answers again.
        gate.Set();
        await Wait.UntilAsync(() => java.Driver.Bridge?.Busy is null, TimeSpan.FromSeconds(5), "bridge recovered");
        tief.ActionGate = null;
        var again = await executor.ExecuteAsync(
            await java.SingleAsync("push-button[name=\"Tief\"]"), new ActionRequest { Kind = ActionKind.Click }, Plan(JavaActionableDriver.DoAction), Ct);
        Assert.False(again.Dispatched);
        Assert.Equal(2, java.Jab.ActionCalls.Count);
        java.AssertClean();
    }

    [Fact]
    public async Task Text_is_set_verified_and_appended_without_ever_appearing_in_a_call_record()
    {
        using var java = new JavaTestFixture();
        var field = Editable(java, "text", "Name", "alt");
        var executor = Executor(java);
        var node = await java.SingleAsync("text[name=\"Name\"]");

        var state = await new JavaActionableDriver(java.Driver).ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Ct);
        Assert.True(state.IsEditable);
        Assert.False(state.IsSensitive);
        Assert.Equal(JavaActionableDriver.SetText, state.SemanticMethod);
        var typed = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "Grüße 😀" }, Plan(JavaActionableDriver.SetText), Ct);
        Assert.True(typed.Verified);
        Assert.Equal("Grüße 😀", field.Text);
        var appended = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "!", Replace = false }, Plan(JavaActionableDriver.SetText), Ct);
        Assert.True(appended.Verified);
        Assert.Equal("Grüße 😀!", field.Text);
        Assert.Equal("Grüße 😀!", await executor.ReadValueAsync(node, Ct));
        Assert.DoesNotContain(java.Jab.ActionCalls, c => c.Contains("Grüße", StringComparison.Ordinal));
        Assert.DoesNotContain(java.Logs, l => l.Contains("Grüße", StringComparison.Ordinal));

        // Not editable (read-only text): refused before anything is sent.
        field.ExtraStates.Remove("editable");
        await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Plan(JavaActionableDriver.SetText), Ct));
        Assert.Equal(2, java.Jab.ActionCalls.Count);
        java.AssertClean();
    }

    /// <summary>AK-G3: password text is sensitive, set without being read back, never appended to, and its value is never read.</summary>
    [Fact]
    public async Task Password_text_is_sensitive_and_never_read()
    {
        using var java = new JavaTestFixture();
        var password = Editable(java, "password text", "Kennwort", "geheim");
        var executor = Executor(java);
        var node = await java.SingleAsync("password-text[name=\"Kennwort\"]");
        var actionable = new JavaActionableDriver(java.Driver);

        var state = await actionable.ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Ct);
        Assert.True(state.IsSensitive);
        Assert.Equal(JavaActionableDriver.SetText, state.SemanticMethod);
        Assert.Null((await actionable.ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x", Replace = false }, Ct)).SemanticMethod);
        Assert.Null(await executor.ReadValueAsync(node, Ct));

        var typed = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "S3cr3t", Sensitive = true }, Plan(JavaActionableDriver.SetText), Ct);
        Assert.Null(typed.Verified);
        Assert.Equal("S3cr3t", password.Text);
        await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x", Replace = false, Sensitive = true }, Plan(JavaActionableDriver.SetText), Ct));

        // Review S21b: the guard saw a normal field (Sensitive false) – a field that is password text now is never typed into.
        await Assert.ThrowsAsync<ElementStaleException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "other" }, Plan(JavaActionableDriver.SetText), Ct));
        Assert.Equal(["setText password text 'Kennwort' length 6"], java.Jab.ActionCalls);
        java.AssertClean(); // FakeJab records a violation for every getAccessibleTextRange on password text
    }

    [Fact]
    public async Task Selection_of_list_items_by_name_position_and_item_and_of_a_combo_box()
    {
        using var java = new JavaTestFixture();
        var list = new FakeComponent("list", "Farben", 310, 170, 100, 60) { Selection = true };
        foreach (var (name, i) in new[] { "Rot", "Grün", "Blau" }.Select((n, i) => (n, i)))
        {
            var item = new FakeComponent("label", name, 310, 170 + (i * 18), 100, 18);
            item.ExtraStates.Add("selectable");
            list.Add(item);
        }

        var popup = new FakeComponent("list", null, 0, 0, 0, 0) { Selection = true };
        foreach (var name in new[] { "Einfach", "Experte" })
        {
            var item = new FakeComponent("label", name, 0, 0, 0, 0);
            item.ExtraStates.Add("selectable");
            popup.Add(item);
        }

        var combo = new FakeComponent("combo box", "Modus", 310, 200, 100, 20, new FakeComponent("popup menu", null, 0, 0, 0, 0, popup))
        {
            Selection = true,
            SingleSelection = true,
        };
        combo.Selected.Add(0);
        java.Root.Find("Lieferant").Add(list).Add(combo);
        var executor = Executor(java);

        var farben = await java.SingleAsync("list[name=\"Farben\"]");
        Assert.True((await executor.ExecuteAsync(farben, Select(itemText: "Grün"), Plan(JavaActionableDriver.Select), Ct)).Verified);
        Assert.Equal([1], list.Selected);
        Assert.True((await executor.ExecuteAsync(farben, Select(itemNth: 3, additive: true), Plan(JavaActionableDriver.Select), Ct)).Verified);
        Assert.Equal([1, 2], list.Selected);
        var rot = await java.SingleAsync("label[name=\"Rot\"]");
        Assert.True((await executor.ExecuteAsync(rot, new ActionRequest { Kind = ActionKind.Select }, Plan(JavaActionableDriver.Select), Ct)).Verified);
        Assert.Equal([0], list.Selected);

        var modus = await java.SingleAsync("combo-box[name=\"Modus\"]");
        Assert.True((await executor.ExecuteAsync(modus, Select(itemText: "Experte"), Plan(JavaActionableDriver.Select), Ct)).Verified);
        Assert.Equal([1], combo.Selected);
        Assert.DoesNotContain(java.Jab.ActionCalls, c => c.StartsWith("clearSelection combo", StringComparison.Ordinal));

        // Not found: only transient references were read, all released.
        await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await executor.ExecuteAsync(farben, Select(itemText: "Lila"), Plan(JavaActionableDriver.Select), Ct));
        java.AssertClean();
    }

    [Fact]
    public async Task Focus_requests_the_focus_and_verifies_it()
    {
        using var java = new JavaTestFixture();
        var field = Editable(java, "text", "Name", "");
        var executor = Executor(java);
        var node = await java.SingleAsync("text[name=\"Name\"]");
        var result = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Focus }, Plan(JavaActionableDriver.RequestFocus), Ct);
        Assert.True(result.Verified);
        Assert.Same(field, java.Jab.Focused);
        Assert.True(await executor.FocusAsync(node, Ct));
        java.AssertClean();
    }

    /// <summary>
    /// Review S21b: the bridge copies <c>setTextContents</c> into a 1024-char package buffer – a longer text (also after appending)
    /// would be cut and the field's content lost. Such texts have no semantic way (auto types by hardware) and are never sent.
    /// </summary>
    [Fact]
    public async Task Texts_longer_than_the_bridge_buffer_are_never_sent()
    {
        using var java = new JavaTestFixture();
        var field = Editable(java, "text", "Name", new string('a', 1000));
        var executor = Executor(java);
        var node = await java.SingleAsync("text[name=\"Name\"]");
        var actionable = new JavaActionableDriver(java.Driver);

        var tooLong = await actionable.ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = new string('b', 1024) }, Ct);
        Assert.Null(tooLong.SemanticMethod);
        Assert.True(tooLong.HardwarePossible);
        Assert.Equal(JavaActionableDriver.SetText,
            (await actionable.ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = new string('b', 1023) }, Ct)).SemanticMethod);

        var append = await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = new string('c', 100), Replace = false }, Plan(JavaActionableDriver.SetText), Ct));
        Assert.Equal("unsupported", append.Reason);
        Assert.Empty(java.Jab.ActionCalls);
        Assert.Equal(1000, field.Text!.Length);
        java.AssertClean();
    }

    /// <summary>AK-G1: reading the action state for every kind of action is a pure read.</summary>
    [Fact]
    public async Task Reading_the_action_state_never_makes_a_mutating_call()
    {
        using var java = new JavaTestFixture();
        Editable(java, "text", "Name", "x");
        var actionable = new JavaActionableDriver(java.Driver);
        foreach (var name in new[] { "push-button[name=\"Tief\"]", "text[name=\"Name\"]", "page-tab-list[name=\"Bereiche\"]" })
        {
            var node = await java.SingleAsync(name);
            foreach (var request in new ActionRequest[]
                     {
                         new() { Kind = ActionKind.Click }, new() { Kind = ActionKind.Invoke }, new() { Kind = ActionKind.Type, Text = "x" },
                         new() { Kind = ActionKind.Type, Text = "x", Replace = false }, new() { Kind = ActionKind.Focus },
                         new() { Kind = ActionKind.Select }, Select(itemNth: 1),
                     })
            {
                await actionable.ReadStateAsync(node, request, Ct);
            }
        }

        Assert.Empty(java.Jab.ActionCalls);
        Assert.Null(java.Jab.Focused);
        java.AssertClean();
    }

    [Fact]
    public async Task A_removed_target_is_stale_and_nothing_is_sent_or_leaked()
    {
        using var java = new JavaTestFixture();
        var executor = Executor(java);
        var node = await java.SingleAsync("push-button[name=\"Tief\"]");
        java.Root.Find("Tief").Detach();
        await Assert.ThrowsAsync<ElementStaleException>(async () =>
            await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Plan(JavaActionableDriver.DoAction), Ct));
        Assert.Empty(java.Jab.ActionCalls);
        java.AssertClean();
    }

    [Fact]
    public void State_mapping_follows_D2_and_the_kind_of_element()
    {
        static JavaActionFacts Facts(string role, string states, string? action = null, bool text = false, bool selection = false) =>
            new(role, states, new NodeBounds(0, 0, 10, 10), action, text, selection, 1, 2);
        var button = Facts("push-button", "enabled,focusable,visible,showing", "Klicken");

        var click = JavaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Click });
        Assert.Equal((JavaActionableDriver.DoAction, true, true), (click.SemanticMethod, click.SemanticMayBlock, click.HardwarePossible));
        Assert.Null(JavaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Click, ClickCount = 2 }).SemanticMethod);
        Assert.False(JavaActionableDriver.StateFor(button, new ActionRequest { Kind = ActionKind.Invoke }).HardwarePossible);
        Assert.Null(JavaActionableDriver.StateFor(Facts("label", "enabled,showing"), new ActionRequest { Kind = ActionKind.Click }).SemanticMethod);

        var hidden = JavaActionableDriver.StateFor(Facts("push-button", "enabled,visible", "Klicken"), new ActionRequest { Kind = ActionKind.Click });
        Assert.True(hidden.IsOffscreen);
        Assert.False(JavaActionableDriver.StateFor(Facts("push-button", "focusable,showing", "Klicken"), new ActionRequest { Kind = ActionKind.Click }).IsEnabled);

        var readOnly = JavaActionableDriver.StateFor(Facts("text", "enabled,showing", text: true), new ActionRequest { Kind = ActionKind.Type, Text = "x" });
        Assert.False(readOnly.IsEditable);
        Assert.Null(readOnly.SemanticMethod);
        Assert.Equal(JavaActionableDriver.Select,
            JavaActionableDriver.StateFor(Facts("combo-box", "enabled,showing", selection: true), Select(itemText: "a")).SemanticMethod);
        Assert.Null(JavaActionableDriver.StateFor(Facts("panel", "enabled,showing"), Select(itemText: "a")).SemanticMethod);
        Assert.Null(JavaActionableDriver.StateFor(Facts("text", "enabled,showing,editable", text: true), new ActionRequest { Kind = ActionKind.Focus }).SemanticMethod);
    }

    /// <summary>
    /// AK-G1 for Java: the mutating bridge calls are made only by the action work (through <c>JabSession</c>), and only the daemon's
    /// executor factory creates the executor; read paths and the actionable driver never reach them.
    /// </summary>
    [Fact]
    public void Mutating_bridge_calls_are_reachable_only_from_the_action_work()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var users = new Dictionary<string, string[]>
        {
            [".DoAction("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            [".SetTextContents("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            [".RequestFocus("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            [".AddSelection("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            [".ClearSelection("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            [".ReplaceSelection("] = ["Uix.Driver.Java/Actions/JavaActionWork.cs", "Uix.Driver.Java/Jab/JabSession.cs"],
            ["JavaActionWork."] = ["Uix.Driver.Java/Actions/JavaActionExecutor.cs"],
            ["new JavaActionExecutor("] = ["Uix.Daemon/Windows/WindowsActionExecutors.cs"],
        };
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            scanned++;
            var relative = Path.GetRelativePath(src, file).Replace(Path.DirectorySeparatorChar, '/');
            var text = File.ReadAllText(file);
            foreach (var (token, allowed) in users)
            {
                Assert.False(text.Contains(token, StringComparison.Ordinal) && !allowed.Contains(relative), $"{relative} uses {token}");
            }
        }

        Assert.True(scanned > 50);
    }

    private static JavaActionExecutor Executor(JavaTestFixture java) =>
        new(java.Driver, prepareTimeout: TimeSpan.FromSeconds(2), returnDeadline: TimeSpan.FromMilliseconds(300), verifyDeadline: TimeSpan.FromSeconds(1));

    private static ActionPlan Plan(string method) => new(ActionMode.Semantic, method);

    private static ActionRequest Select(string? itemText = null, int? itemNth = null, bool additive = false) =>
        new() { Kind = ActionKind.Select, ItemText = itemText, ItemNth = itemNth, Additive = additive };

    private static FakeComponent Editable(JavaTestFixture java, string role, string name, string text)
    {
        var field = new FakeComponent(role, name, 120, 200, 100, 20) { Text = text };
        field.ExtraStates.Add("editable");
        java.Root.Find("Kunde").Add(field);
        return field;
    }
}
