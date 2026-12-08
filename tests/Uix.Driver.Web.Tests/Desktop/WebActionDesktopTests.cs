using System.Diagnostics;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests.Desktop;

/// <summary>S29a E2E in Playwright-Chromium (SPEC-PHASE6 §13; the harness navigates through DevTools, Uix never).</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebActionChromiumDesktopTests(ExtensionChromiumActionFixture fixture)
    : WebActionDesktopTests(fixture), IClassFixture<ExtensionChromiumActionFixture>;

/// <summary>S29a E2E in a private Edge started without any <c>--remote-debugging-port</c>.</summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebActionEdgeDesktopTests(ExtensionEdgeActionFixture fixture)
    : WebActionDesktopTests(fixture), IClassFixture<ExtensionEdgeActionFixture>
{
    [Fact]
    public void The_browser_has_no_debugging_port()
    {
        Fixture.RequireBrowser();
        Assert.Equal(0, Fixture.Browser!.Port);
        Assert.DoesNotContain(ProcessTable.Query("msedge.exe"), p =>
            p.CommandLine.Contains(Fixture.Browser.ProfileDirectory, StringComparison.OrdinalIgnoreCase) &&
            p.CommandLine.Contains("--remote-debugging", StringComparison.Ordinal));
    }
}

/// <summary>
/// S29a E2E (SPEC-PHASE6 §9/§13, AK-W6): actions through the extension against the action page of the Web TestApp: click, type,
/// select, invoke and focus, open and closed shadow DOM, same-origin iframe, OOPIF, the password lock and the auto-wait for a delayed
/// button. The page logs every event into <c>#log</c>, read back through <c>web::</c> (secrets only as their length). Semantic only;
/// no hardware input.
/// </summary>
public abstract class WebActionDesktopTests(ExtensionActionFixture fixture)
{
    private protected ExtensionActionFixture Fixture => fixture;

    private const string Secret = "Gx7-geheim-Q2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Target(string inner) => $"{fixture.Window} >> web::{inner}";

    private async Task<ActionResult> RunAsync(string method, object parameters)
    {
        await using var client = await fixture.ConnectAsync(Ct);
        return await client.InvokeAsync<ActionResult>(method, parameters, Ct);
    }

    private async Task<UixRpcException> FailAsync(string method, object parameters)
    {
        await using var client = await fixture.ConnectAsync(Ct);
        return await Assert.ThrowsAsync<UixRpcException>(async () => await client.InvokeAsync<ActionResult>(method, parameters, Ct));
    }

    /// <summary>The entries of the page's <c>#log</c>, read through the extension.</summary>
    private async Task<IReadOnlyList<string>> LogAsync()
    {
        var items = await fixture.MatchAsync(" >> web::ol[attr.id=\"log\"] > li", Ct);
        return items.Select(i => i.GetAttribute("text") ?? i.GetAttribute("name") ?? "").ToArray();
    }

    private async Task ExpectLogAsync(string entry)
    {
        var found = await ExtensionFixture.WaitAsync(async () => (await LogAsync()).Contains(entry), TimeSpan.FromSeconds(5));
        Assert.True(found, $"'{entry}' not in the page log: {string.Join(" | ", await LogAsync())}");
    }

    private static void AssertSemantic(ActionResult result, string method)
    {
        Assert.True(result.Executed);
        Assert.Equal((ActionMode.Semantic, method), (result.Mode, result.Method));
        Assert.Contains("SyntheticEvents", result.Warnings);
    }

    [Fact]
    public async Task Click_invoke_and_focus_reach_the_page_without_devtools()
    {
        fixture.RequireBrowser();
        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"go\"]") }), "web.click");
        await ExpectLogAsync("click go");

        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"go\"]"), ClickCount = 2, Modifiers = ["ctrl"] }), "web.click");
        await ExpectLogAsync("click go x2 ctrl");
        await ExpectLogAsync("dblclick go");

        // Like a real mouse the first click of a double click carries detail 1, the second 2 (S29a review).
        var clicks = (await LogAsync()).Where(e => e.StartsWith("click go", StringComparison.Ordinal) || e == "dblclick go").TakeLast(3);
        Assert.Equal(["click go ctrl", "click go x2 ctrl", "dblclick go"], clicks);

        AssertSemantic(await RunAsync(UixMethods.ActionInvoke, new InvokeParams { Selector = Target("button[attr.id=\"go\"]") }), "web.click");

        var focus = await RunAsync(UixMethods.ActionFocus, new FocusParams { Selector = Target("textarea[attr.id=\"notes\"]") });
        AssertSemantic(focus, "web.focus");
        Assert.True(focus.Verified);

        // `focus notes` only arrives while the browser window has the system focus (Chromium); the page's own view of the active
        // element does not depend on it.
        await ExpectLogAsync("active notes");
    }

    [Fact]
    public async Task Type_replaces_or_appends_and_select_picks_the_option()
    {
        fixture.RequireBrowser();
        var type = await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"name\"]"), Text = "Hallo Welt" });
        AssertSemantic(type, "web.insertText");
        Assert.True(type.Verified);
        await ExpectLogAsync("input name=Hallo Welt");

        var append = await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"name\"]"), Text = "!", Replace = false });
        Assert.True(append.Verified);
        await ExpectLogAsync("input name=Hallo Welt!");

        var ce = await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("div[attr.id=\"ce\"]"), Text = "Inhalt" });
        Assert.True(ce.Verified);

        var select = await RunAsync(UixMethods.ActionSelect, new SelectParams { Selector = Target("select[attr.id=\"color\"]"), ItemText = "blau" });
        AssertSemantic(select, "web.selectOption");
        Assert.True(select.Verified);
        await ExpectLogAsync("change color=blau");

        var multi = await RunAsync(UixMethods.ActionSelect, new SelectParams { Selector = Target("select[attr.id=\"multi\"]"), ItemText = "c", Additive = true });
        Assert.True(multi.Verified);
        await ExpectLogAsync("change multi=a,c");

        var lila = await FailAsync(UixMethods.ActionSelect, new SelectParams { Selector = Target("select[attr.id=\"color\"]"), ItemText = "lila", TimeoutMs = 500 });
        Assert.Equal((UixErrorCodes.NotActionable, "notEnabled"), (lila.Code, lila.ActionError?.Reason));
    }

    [Fact]
    public async Task Shadow_dom_open_and_closed_is_reachable()
    {
        fixture.RequireBrowser();
        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"sh-open-btn\"]") }), "web.click");
        await ExpectLogAsync("click sh-open-btn");
        Assert.True((await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"sh-in\"]"), Text = "offen" })).Verified);
        await ExpectLogAsync("input sh-in=offen");

        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.data-testid=\"sh-closed-btn\"]") }), "web.click");
        await ExpectLogAsync("click sh-closed-btn");
        Assert.True((await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.data-testid=\"sh-closed-in\"]"), Text = "zu" })).Verified);
        await ExpectLogAsync("input sh-closed-in=zu");
    }

    [Fact]
    public async Task Same_origin_frame_and_oopif_are_reachable()
    {
        fixture.RequireBrowser();
        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"frame-btn\"]") }), "web.click");
        await ExpectLogAsync("click frame-btn");
        Assert.True((await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"frame-in\"]"), Text = "rahmen" })).Verified);
        await ExpectLogAsync("input frame-in=rahmen");

        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"oop-btn\"]"), Modifiers = ["ctrl"] }), "web.click");
        await ExpectLogAsync("click oop-btn ctrl");
        Assert.True((await RunAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"oop-in\"]"), Text = "fremd" })).Verified);
        await ExpectLogAsync("input oop-in=fremd");
    }

    [Fact]
    public async Task Password_and_one_time_code_fields_are_locked_and_the_text_appears_nowhere()
    {
        fixture.RequireBrowser();
        foreach (var field in new[] { "input[attr.id=\"pw\"]", "input[attr.id=\"otp\"]" })
        {
            var error = await FailAsync(UixMethods.ActionType, new TypeParams { Selector = Target(field), Text = Secret });
            Assert.Equal((UixErrorCodes.ActionDenied, "sensitiveTarget"), (error.Code, error.ActionError?.Reason));
            Assert.DoesNotContain(Secret, error.Message, StringComparison.Ordinal);
        }

        await Task.Delay(300, Ct);
        Assert.DoesNotContain(await LogAsync(), l => l.StartsWith("input pw", StringComparison.Ordinal) || l.StartsWith("input otp", StringComparison.Ordinal));

        // The field's value is never read: the snapshot shows the field without value, the audit and log never the text.
        var pw = Assert.Single(await fixture.MatchAsync(" >> web::input[attr.id=\"pw\"]", Ct));
        Assert.Null(pw.GetAttribute("value"));
        var audit = File.Exists(fixture.AuditPath) ? await File.ReadAllTextAsync(fixture.AuditPath, Ct) : "";
        Assert.Contains("sensitiveTarget", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Auto_wait_until_the_delayed_button_is_enabled_and_blocked_targets_send_nothing()
    {
        fixture.RequireBrowser();
        await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"arm\"]") });
        var watch = Stopwatch.StartNew();
        var delayed = await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"delayed\"]"), TimeoutMs = 5000 });
        AssertSemantic(delayed, "web.click");
        Assert.True(watch.ElapsedMilliseconds >= 300, $"clicked after {watch.ElapsedMilliseconds} ms, before the button was enabled");
        await ExpectLogAsync("delayed enabled");
        await ExpectLogAsync("click delayed");

        var off = await FailAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"off\"]"), TimeoutMs = 500 });
        Assert.Equal((UixErrorCodes.NotActionable, "notEnabled"), (off.Code, off.ActionError?.Reason));
        var covered = await FailAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"covered\"]"), TimeoutMs = 500 });
        Assert.Equal((UixErrorCodes.NotActionable, "occluded"), (covered.Code, covered.ActionError?.Reason));
        var readOnly = await FailAsync(UixMethods.ActionType, new TypeParams { Selector = Target("input[attr.id=\"ro\"]"), Text = "x", TimeoutMs = 500 });
        Assert.Equal((UixErrorCodes.NotActionable, "notEditable"), (readOnly.Code, readOnly.ActionError?.Reason));
        var keys = await FailAsync(UixMethods.ActionSendKeys, new SendKeysParams { Selector = Target("input[attr.id=\"name\"]"), Keys = "Enter", Mode = ActionMode.Semantic });
        Assert.Equal((UixErrorCodes.NotActionable, "noSemanticEquivalent"), (keys.Code, keys.ActionError?.Reason));

        await Task.Delay(300, Ct);
        var log = await LogAsync();
        Assert.DoesNotContain("click off", log);
        Assert.DoesNotContain("click covered", log);
        Assert.DoesNotContain("click overlay", log);
    }

    [Fact]
    public async Task A_target_below_the_fold_is_scrolled_into_view()
    {
        fixture.RequireBrowser();
        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"far\"]") }), "web.click");
        await ExpectLogAsync("click far");
        AssertSemantic(await RunAsync(UixMethods.ActionClick, new ClickParams { Selector = Target("button[attr.id=\"go\"]") }), "web.click"); // and back up
    }
}
