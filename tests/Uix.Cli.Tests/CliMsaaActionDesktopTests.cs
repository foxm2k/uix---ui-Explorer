using System.Diagnostics;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// S21b, AK-MS2 against the real MSAA TestApp (<c>--actions</c>) and a real <c>uix.exe daemon --allow-actions</c> (private pipe,
/// <c>--exit-with</c>, <c>--no-hardware</c>): default action, value, selection of simple children (child ids), focus, the protected
/// field (AK-G3), <c>E_NOTIMPL</c> → hardware fallback in <c>auto</c> (dry run), a default action with a modal loop → <c>dispatched</c>
/// while the process stays reachable, auto-waiting, and a read-only daemon that never dispatches (AK-G1). Every reaction is checked
/// through the TestApp's action log; cursor and foreground stay exactly unchanged (MSAA never activates a window).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliMsaaActionDesktopTests : IDisposable
{
    private const string Window = "window[name=\"Uix MSAA Actions\"] >> ";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-msaa-act", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public CliMsaaActionDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AK_MS2_default_action_value_selection_and_focus()
    {
        var (app, log) = Launch();
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();
        await using var guard = await DesktopGuard.StartAsync();

        var click = await Act(guard, app, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]" });
        Assert.Equal("msaa.doDefaultAction", click.Method);
        Assert.Null(click.Dispatched);
        await log.WaitForAsync("click Ausführen");
        await Act(guard, app, client, UixMethods.ActionInvoke, new InvokeParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]" });
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "click Ausführen") == 2);
        await Act(guard, app, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::check-button[name=\"Option\"]" });
        await log.WaitForAsync("toggle Option=True");

        var type = await Act(guard, app, client, UixMethods.ActionType, new TypeParams { Selector = Window + "msaa::text[name=\"Name\"]", Text = "Grüße äöü ß € 😀" });
        Assert.Equal("msaa.putValue", type.Method);
        Assert.True(type.Verified);
        await log.WaitForAsync("value Name length 16"); // UTF-16 units (the emoji is two)
        var append = await Act(guard, app, client, UixMethods.ActionType, new TypeParams { Selector = Window + "msaa::text[name=\"Name\"]", Text = "!", Replace = false });
        Assert.True(append.Verified);
        await log.WaitForAsync("value Name length 17");
        var value = await client.InvokeAsync<SelectorValidateResult>(
            UixMethods.SelectorValidate, new SelectorValidateParams { Text = Window + "msaa::text[name=\"Name\", value=\"Grüße äöü ß € 😀!\"]", TimeoutMs = 5000 }, Ct);
        Assert.Equal(1, value.Count);

        // Simple children (child ids) of a list: by name, by position (additive), and the item itself as the target.
        var select = await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = Window + "msaa::list[name=\"Farben\"]", ItemText = "Grün" });
        Assert.Equal("msaa.select", select.Method);
        Assert.True(select.Verified);
        await log.WaitForAsync("select Farben=Grün");
        await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = Window + "msaa::list[name=\"Farben\"]", ItemNth = 3, Additive = true });
        await log.WaitForAsync("select Farben=Grün,Blau");
        var item = await Act(guard, app, client, UixMethods.ActionSelect, new SelectParams { Selector = Window + "msaa::list-item[childid=\"1\"]" });
        Assert.True(item.Verified);
        await log.WaitForAsync("select Farben=Rot");

        var focus = await Act(guard, app, client, UixMethods.ActionFocus, new FocusParams { Selector = Window + "msaa::text[name=\"Name\"]" });
        Assert.Equal("msaa.select", focus.Method);
        Assert.True(focus.Verified);
        await log.WaitForAsync("focus Name");

        var missing = await daemon.RawAsync(UixMethods.ActionSelect, $$"""{"selector":{{Json(Window + "msaa::list[name=\"Farben\"]")}},"itemText":"Lila","timeoutMs":0}""");
        Assert.Equal("notFound", ActionDaemon.Reason(missing));
        var readOnly = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Nur lesen\"]")}},"text":"x","mode":"semantic","timeoutMs":0}""");
        Assert.Equal("noSemanticEquivalent", ActionDaemon.Reason(readOnly));

        // put_accValue answers E_NOTIMPL: nothing was changed, NotActionable unsupported (no retry, no fallback).
        var notImplemented = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Ohne Wert\"]")}},"text":"x"}""");
        Assert.Equal(UixErrorCodes.NotActionable, ActionDaemon.Code(notImplemented));
        Assert.Equal("unsupported", ActionDaemon.Reason(notImplemented));
        Assert.Contains("\"outcome\":\"executed\"", daemon.Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain("Grüße", daemon.Audit() + daemon.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_G3_the_protected_field_is_refused_by_default_and_its_secret_never_appears()
    {
        var (_, log) = Launch();
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        var refused = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Kennwort\"]")}},"text":"S3cr3t-Msaa"}""");
        Assert.Equal("sensitiveTarget", ActionDaemon.Reason(refused));
        Assert.DoesNotContain("S3cr3t-Msaa", refused.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("password", StringComparison.Ordinal));

        var allowing = Own(await ActionDaemon.StartAsync(_directory, "--allow-sensitive-input"));
        var typed = await allowing.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Kennwort\"]")}},"text":"S3cr3t-Msaa"}""");
        Assert.Null(ActionDaemon.Code(typed));
        Assert.False(typed.GetProperty("result").TryGetProperty("verified", out _), "a protected field is never read back");
        await log.WaitForAsync("password length 11");

        // Appending would need the secret: never read, so there is no semantic way.
        var append = await allowing.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Kennwort\"]")}},"text":"x","replace":false,"mode":"semantic","timeoutMs":0}""");
        Assert.Equal("noSemanticEquivalent", ActionDaemon.Reason(append));
        Assert.DoesNotContain("S3cr3t-Msaa", typed + append.ToString() + daemon.Audit() + daemon.Log + allowing.Audit() + allowing.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_MS2_without_a_default_action_auto_clicks_by_hardware()
    {
        var (_, log) = Launch();

        // A daemon that may use hardware: only a dry run, nothing is sent.
        var hardware = Own(await ActionDaemon.StartWithHardwareAsync(_directory));
        await using var client = await hardware.ConnectAsync();
        var plan = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Ohne Aktion\"]", DryRun = true }, Ct);
        Assert.Equal(ActionMode.Hardware, plan.Mode);
        Assert.Equal("sendInput.click", plan.Method);
        Assert.False(plan.Executed);
        var withAction = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]", DryRun = true }, Ct);
        Assert.Equal(("msaa.doDefaultAction", ActionMode.Semantic), (withAction.Method, withAction.Mode));

        // A read-only field: hardware typing would be possible in principle, the "editable" check refuses it.
        var readOnly = await hardware.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Nur lesen\"]")}},"text":"x","dryRun":true,"timeoutMs":0}""");
        Assert.Equal("notEditable", ActionDaemon.Reason(readOnly));

        // Without hardware: no silent fallback.
        var semantic = await hardware.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "msaa::push-button[name=\"Ohne Aktion\"]")}},"mode":"semantic","timeoutMs":0}""");
        Assert.Equal("noSemanticEquivalent", ActionDaemon.Reason(semantic));
        var noHardware = Own(await ActionDaemon.StartAsync(_directory));
        var auto = await noHardware.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "msaa::push-button[name=\"Ohne Aktion\"]")}},"timeoutMs":0}""");
        Assert.Equal(UixErrorCodes.ActionDenied, ActionDaemon.Code(auto));
        Assert.DoesNotContain(log.Lines(), l => l.StartsWith("click", StringComparison.Ordinal));
    }

    /// <summary>
    /// A default action that opens a modal loop ("Dialog…", the app keeps pumping): oleacc returns after ~1 s while the dialog is still
    /// open, i.e. right at the 1-s deadline – the result is executed, possibly <c>dispatched</c>, and never blocks the caller; the same
    /// process stays reachable meanwhile. A handler that blocks without pumping ("Blockieren", oleacc returns after ~3 s) is always
    /// <c>dispatched</c> + <c>TargetBusy</c>; until it returns the window is hung and the next action fails fast with <c>Timeout</c>.
    /// </summary>
    [Fact]
    public async Task AK_MS2_a_modal_default_action_never_blocks_and_a_blocking_one_is_dispatched()
    {
        var (_, log) = Launch("--dialog-autoclose-ms 4000");
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        var watch = Stopwatch.StartNew();
        var dialog = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Dialog…\"]" }, Ct);
        Assert.True(dialog.Executed);
        Assert.Equal("msaa.doDefaultAction", dialog.Method);
        Assert.True(dialog.Dispatched is null || dialog.Warnings!.Contains("TargetBusy"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
        await log.WaitForAsync("dialog open");

        // The process stays reachable while the dialog is open.
        var other = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]" }, Ct);
        Assert.True(other.Executed);
        await log.WaitForAsync("click Ausführen");
        var lines = log.Lines().ToList();
        Assert.True(!lines.Contains("dialog closed") || lines.IndexOf("click Ausführen") < lines.IndexOf("dialog closed"), string.Join(" | ", lines));
        await log.WaitForAsync("dialog closed", TimeSpan.FromSeconds(10));

        watch.Restart();
        var block = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Blockieren\"]" }, Ct);
        Assert.True(block.Dispatched);
        Assert.Contains("TargetBusy", block.Warnings);
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(3));
        await log.WaitForAsync("block start");
        var hung = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "msaa::push-button[name=\"Ausführen\"]")}},"timeoutMs":0}""");
        Assert.NotNull(ActionDaemon.Code(hung));
        Assert.Single(log.Lines(), l => l == "click Ausführen");

        await log.WaitForAsync("block end", TimeSpan.FromSeconds(10));
        var after = await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]", TimeoutMs = 8000 }, Ct);
        Assert.Null(after.Dispatched);
        await Wait.UntilAsync(() => log.Lines().Count(l => l == "click Ausführen") == 2);
        Assert.Contains("\"outcome\":\"dispatched\"", daemon.Audit(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AK_W1_a_delayed_enabled_msaa_button_is_clicked_only_after_it_is_enabled()
    {
        var (_, log) = Launch("--delay-ms 1200");
        var daemon = Own(await ActionDaemon.StartAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        var disabled = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "msaa::push-button[name=\"Verzögert\"]")}},"timeoutMs":0}""");
        Assert.Equal("notEnabled", ActionDaemon.Reason(disabled));
        await client.InvokeAsync<ActionResult>(UixMethods.ActionInvoke, new InvokeParams { Selector = Window + "msaa::push-button[name=\"Aktivieren\"]" }, Ct);
        await log.WaitForAsync("armed enable");
        var result = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Verzögert\"]" }, Ct);
        Assert.True(result.Executed);
        Assert.InRange(result.WaitedMs, 500, 5000);
        await log.WaitForAsync("click Verzögert");
    }

    [Fact]
    public async Task AK_G1_a_read_only_daemon_plans_msaa_actions_but_never_dispatches()
    {
        var (_, log) = Launch();
        var daemon = Own(await ActionDaemon.StartReadOnlyAsync(_directory));
        await using var client = await daemon.ConnectAsync();

        var plan = await client.InvokeAsync<ActionResult>(
            UixMethods.ActionClick, new ClickParams { Selector = Window + "msaa::push-button[name=\"Ausführen\"]", DryRun = true }, Ct);
        Assert.Equal("actionsDisabled", plan.Policy);
        Assert.Equal("msaa.doDefaultAction", plan.Method);
        Assert.False(plan.Executed);
        foreach (var (method, json) in new[]
                 {
                     (UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "msaa::push-button[name=\"Ausführen\"]")}}}"""),
                     (UixMethods.ActionType, $$"""{"selector":{{Json(Window + "msaa::text[name=\"Name\"]")}},"text":"x"}"""),
                     (UixMethods.ActionSelect, $$"""{"selector":{{Json(Window + "msaa::list[name=\"Farben\"]")}},"itemNth":1}"""),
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

    private (TestAppSession App, ActionLogFile Log) Launch(string? extra = null)
    {
        var log = new ActionLogFile(Path.Combine(_directory, $"msaa-{Guid.NewGuid():N}.log"));
        var app = Own(TestAppSession.Launch(TestAppKind.Msaa, $"--actions --action-log \"{log.Path}\" {extra}".TrimEnd()));
        return (app, log);
    }

    /// <summary>One semantic action; cursor and foreground must stay exactly as they were (MSAA calls never activate a window).</summary>
    private static async Task<ActionResult> Act(DesktopGuard guard, TestAppSession app, UixClient client, string method, object parameters)
    {
        var before = guard.Snapshot();
        var result = await client.InvokeAsync<ActionResult>(method, parameters, Ct);
        Assert.True(result.Executed, $"{method} not executed");
        Assert.Equal(ActionMode.Semantic, result.Mode);
        guard.AssertUnchanged(before, method, app.ProcessId, strict: true);
        return result;
    }

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);
}
