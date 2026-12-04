using System.Diagnostics;
using System.Text.Json;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S21b, AK-J3 against the Swing TestApp (<c>--actions</c>, the Access Bridge enabled for this JVM only) and a real
/// <c>uix.exe daemon --allow-actions</c> on a private pipe with <c>--exit-with</c>. <c>java.exe</c> is on the allowlist, so every
/// daemon here runs with a policy that allows only <c>java</c> and (except for the hardware dry run) only semantic actions, and
/// every selector is anchored at the TestApp's window with its unique title (CLAUDE.md: the user's Java applications are
/// <c>java.exe</c> too). Reactions are checked through the TestApp's action log; a JOptionPane opened by the default action makes it
/// <c>dispatched</c>, the bridge is busy until the dialog closes (UIA keeps working) and usable again afterwards.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliJavaActionDesktopTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-java-act", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public CliJavaActionDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AK_J3_default_action_text_selection_and_focus()
    {
        var (app, log, window) = Launch();
        var daemon = await StartDaemonAsync();
        await using var client = await daemon.ConnectAsync();
        await using var guard = await DesktopGuard.StartAsync();

        // auto without hardware (policy: semantic only) uses the default action, D2: "as semantic".
        var click = await Act(guard, app, client, UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Ausführen\"]" });
        Assert.Equal("java.doAction", click.Method);
        Assert.Null(click.Dispatched);
        await log.WaitForAsync("click Ausführen");
        await Act(guard, app, client, UixMethods.ActionInvoke, new InvokeParams { Selector = window + "java::push-button[name=\"Ausführen\"]" });
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "click Ausführen") == 2);
        await Act(guard, app, client, UixMethods.ActionClick, new ClickParams { Selector = window + "java::check-box[name=\"Option\"]" });
        await log.WaitForAsync("toggle Option=true");

        var type = await Act(guard, app, client, UixMethods.ActionType, new TypeParams { Selector = window + "java::text[name=\"Name\"]", Text = "Grüße äöü ß € 😀" });
        Assert.Equal("java.setText", type.Method);
        Assert.True(type.Verified);
        await log.WaitForAsync("value Name length 16");
        var append = await Act(guard, app, client, UixMethods.ActionType, new TypeParams { Selector = window + "java::text[name=\"Name\"]", Text = "!", Replace = false });
        Assert.True(append.Verified);
        await log.WaitForAsync("value Name length 17");

        var combo = await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = window + "java::combo-box[name=\"Modus\"]", ItemText = "Experte" });
        Assert.Equal("java.select", combo.Method);
        Assert.True(combo.Verified);
        await log.WaitForAsync("select Modus=Experte");
        await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = window + "java::list[name=\"Farben\"]", ItemText = "Grün" });
        await log.WaitForAsync("select Farben=Grün");
        var additive = await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = window + "java::list[name=\"Farben\"]", ItemNth = 3, Additive = true });
        Assert.True(additive.Verified);
        await log.WaitForAsync("select Farben=Grün,Blau");
        // JList cells report the renderer's role (label) with the state "selectable" (JDK 23).
        var item = await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = window + "java::list[name=\"Farben\"] > java::label[name=\"Rot\"]" });
        Assert.True(item.Verified);
        await log.WaitForAsync("select Farben=Rot");

        var missing = await daemon.RawAsync(UixMethods.ActionSelect, $$"""{"selector":{{Json(window + "java::combo-box[name=\"Modus\"]")}},"itemText":"Nope","timeoutMs":0}""");
        Assert.Equal("notFound", ActionDaemon.Reason(missing));

        // requestFocus may bring the Java window to the front (documented side effect): allowed for the target only.
        var focus = await Act(guard, app, client, UixMethods.ActionFocus, new FocusParams { Selector = window + "java::text[name=\"Name\"]" });
        Assert.Equal("java.requestFocus", focus.Method);
        await log.WaitForAsync("focus Name");

        Assert.Equal(log.Lines(), app.ActionLog()); // the stdin command "log" reports the same lines
        Assert.Contains("\"outcome\":\"executed\"", daemon.Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain("Grüße", daemon.Audit() + daemon.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_J3_a_modal_dialog_is_dispatched_and_the_bridge_is_usable_again()
    {
        var (_, log, window) = Launch("--dialog-autoclose-ms", "4000");
        using var wpf = TestAppSession.Launch();
        var daemon = await StartDaemonAsync();
        await using var client = await daemon.ConnectAsync();

        var watch = Stopwatch.StartNew();
        var dialog = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Dialog…\"]" }, Ct);
        Assert.True(dialog.Executed);
        Assert.Equal("java.doAction", dialog.Method);
        Assert.True(dialog.Dispatched);
        Assert.Contains("TargetBusy", dialog.Warnings);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(4));
        await log.WaitForAsync("dialog open");

        // While the dialog is open the bridge is busy: Java calls fail at once (no action runs), UIA is not affected.
        watch.Restart();
        var busy = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(window + "java::push-button[name=\"Ausführen\"]")}},"timeoutMs":0}""");
        Assert.NotNull(ActionDaemon.Code(busy));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"a busy bridge took {watch.ElapsedMilliseconds} ms");
        var uia = await client.InvokeAsync<SelectorValidateResult>(
            UixMethods.SelectorValidate, new SelectorValidateParams { Text = "window[process=\"Uix.TestApp.Wpf.exe\"] >> button", TimeoutMs = 5000 }, Ct);
        Assert.True(uia.Count > 0);
        if (!log.Lines().Contains("dialog closed"))
        {
            Assert.DoesNotContain("click Ausführen", log.Lines());
        }

        // Once the dialog closed itself, the bridge answers again.
        await log.WaitForAsync("dialog closed", TimeSpan.FromSeconds(10));
        var after = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Ausführen\"]", TimeoutMs = 8000 }, Ct);
        Assert.True(after.Executed);
        Assert.Null(after.Dispatched);
        await log.WaitForAsync("click Ausführen");
        Assert.Contains("\"outcome\":\"dispatched\"", daemon.Audit(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task D2_auto_clicks_java_by_hardware_when_the_policy_allows_it_and_never_falls_back()
    {
        var (_, log, window) = Launch();
        var daemon = await StartDaemonAsync(["semantic", "hardware"], hardware: true); // dry runs only: nothing is sent
        await using var client = await daemon.ConnectAsync();

        var auto = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Ausführen\"]", DryRun = true }, Ct);
        Assert.Equal((ActionMode.Hardware, "sendInput.click"), (auto.Mode, auto.Method));
        var semantic = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Ausführen\"]", Mode = ActionMode.Semantic, DryRun = true }, Ct);
        Assert.Equal((ActionMode.Semantic, "java.doAction"), (semantic.Mode, semantic.Method));
        var invoke = await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = window + "java::push-button[name=\"Ausführen\"]", DryRun = true }, Ct);
        Assert.Equal((ActionMode.Semantic, "java.doAction"), (invoke.Mode, invoke.Method));
        var type = await client.InvokeAsync<ActionResult>(UixMethods.ActionType, new TypeParams { Selector = window + "java::text[name=\"Name\"]", Text = "x", DryRun = true }, Ct);
        Assert.Equal((ActionMode.Semantic, "java.setText"), (type.Mode, type.Method));

        // D2 strictly: auto chose hardware, so a covered button is "occluded" – no silent fallback to the blocking default action.
        var covered = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(window + "java::push-button[name=\"Verdeckt\"]")}},"dryRun":true,"timeoutMs":300}""");
        Assert.Equal((UixErrorCodes.NotActionable, "occluded"), (ActionDaemon.Code(covered), ActionDaemon.Reason(covered)));
        var coveredSemantic = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Verdeckt\"]", Mode = ActionMode.Semantic, DryRun = true }, Ct);
        Assert.Equal("java.doAction", coveredSemantic.Method);
        Assert.Equal(["ready"], log.Lines());
    }

    [Fact]
    public async Task AK_W1_a_delayed_enabled_java_button_is_clicked_only_after_it_is_enabled()
    {
        var (_, log, window) = Launch("--delay-ms", "1200");
        var daemon = await StartDaemonAsync();
        await using var client = await daemon.ConnectAsync();

        var disabled = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(window + "java::push-button[name=\"Verzögert\"]")}},"timeoutMs":0}""");
        Assert.Equal("notEnabled", ActionDaemon.Reason(disabled));
        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = window + "java::push-button[name=\"Aktivieren\"]" }, Ct);
        await log.WaitForAsync("armed enable");
        var result = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Verzögert\"]" }, Ct);
        Assert.True(result.Executed);
        Assert.InRange(result.WaitedMs, 500, 5000);
        await log.WaitForAsync("click Verzögert");
    }

    [Fact]
    public async Task AK_G3_password_text_is_refused_by_default_and_its_secret_never_appears()
    {
        var (_, log, window) = Launch();
        var daemon = await StartDaemonAsync();
        var refused = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(window + "java::password-text[name=\"Kennwort\"]")}},"text":"S3cr3t-Java"}""");
        Assert.Equal("sensitiveTarget", ActionDaemon.Reason(refused));
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("password", StringComparison.Ordinal));

        var allowing = await StartDaemonAsync(options: "--allow-sensitive-input");
        var typed = await allowing.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(window + "java::password-text[name=\"Kennwort\"]")}},"text":"S3cr3t-Java"}""");
        Assert.Null(ActionDaemon.Code(typed));
        Assert.False(typed.GetProperty("result").TryGetProperty("verified", out _), "password text is never read back");
        await log.WaitForAsync("password length 11");
        var append = await allowing.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(window + "java::password-text[name=\"Kennwort\"]")}},"text":"x","replace":false,"timeoutMs":0}""");
        Assert.NotNull(ActionDaemon.Code(append));
        Assert.DoesNotContain("S3cr3t-Java", refused.ToString() + typed + append + daemon.Audit() + daemon.Log + allowing.Audit() + allowing.Log + string.Join("|", log.Lines()),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_G1_a_read_only_daemon_plans_java_actions_but_never_dispatches()
    {
        var (_, log, window) = Launch();
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        var plan = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = window + "java::push-button[name=\"Ausführen\"]", Mode = ActionMode.Semantic, DryRun = true }, Ct);
        Assert.Equal(("actionsDisabled", "java.doAction"), (plan.Policy, plan.Method));
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionClick, $$"""{"selector":{{Json(window + "java::push-button[name=\"Ausführen\"]")}}}"""),
                     (UixMethods.ActionType, $$"""{"selector":{{Json(window + "java::text[name=\"Name\"]")}},"text":"x"}"""),
                     (UixMethods.ActionSelect, $$"""{"selector":{{Json(window + "java::list[name=\"Farben\"]")}},"itemNth":1}"""),
                     (UixMethods.ActionFocus, $$"""{"selector":{{Json(window + "java::text[name=\"Name\"]")}}}"""),
                 })
        {
            Assert.Equal(UixErrorCodes.ActionsDisabled, ActionDaemon.Code(await daemon.RawAsync(method, json)));
        }

        Assert.Equal(["ready"], log.Lines());
    }

    public void Dispose()
    {
        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            try
            {
                _resources[i].Dispose();
            }
            catch (Exception ex)
            {
                TestContext.Current.SendDiagnosticMessage($"cleanup: {ex.Message}");
            }
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    /// <returns>The app, its action log and the window prefix of every selector (anchored at the unique title).</returns>
    private (SwingTestApp App, ActionLogFile Log, string Window) Launch(params string[] extra)
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"swing-{Guid.NewGuid():N}.log"));
        var app = Own(SwingTestApp.Launch(
            title: $"Uix Swing Actions {Guid.NewGuid().ToString("N")[..8]}", x: 760, y: 480, extra: ["--actions", "--action-log", log.Path, .. extra]));
        return (app, log, app.Selector + " >> ");
    }

    /// <summary>A daemon whose policy allows only <c>java</c> (and only semantic actions unless given), never the user's other apps.</summary>
    private async Task<ActionDaemon> StartDaemonAsync(string[]? modes = null, bool hardware = false, params string[] options)
    {
        var policy = Path.Combine(_directory, $"policy-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(policy, JsonSerializer.Serialize(new { actions = new { techs = new[] { "java" }, modes = modes ?? ["semantic"] } }), Ct);
        return Own(await ActionDaemon.StartForSwingAsync(_directory, policy, hardware, options));
    }

    /// <summary>One semantic action; the cursor stays, and no application other than the Java target comes to the front.</summary>
    private static async Task<ActionResult> Act(DesktopGuard guard, SwingTestApp app, UixClient client, string method, object parameters)
    {
        var before = guard.Snapshot();
        var result = await client.InvokeAsync<ActionResult>(method, parameters, Ct);
        Assert.True(result.Executed, $"{method} not executed");
        Assert.Equal(ActionMode.Semantic, result.Mode);
        guard.AssertUnchanged(before, method, app.ProcessId);
        return result;
    }

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
