using System.Diagnostics;
using System.Text.Json;
using Uix.Client;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-C4 (S21a) against a private Edge (own temporary profile) with the Web TestApp's action page and a real
/// <c>uix.exe daemon --allow-actions</c> on a private pipe with <c>--exit-with</c>. Because <c>msedge.exe</c> is on its allowlist, the
/// daemon runs with a policy that allows only <c>cdp</c>, only semantic actions and only the test server's origins, and every
/// selector is anchored at the test page's window: the user's browser is never acted on (and with auto-discovery at most read via
/// <c>/json/version</c>, as in <see cref="CliCdpDesktopTests"/>). No hardware input: page events need neither the OS mouse nor the
/// foreground, so cursor and foreground window must stay exactly as they were. Every reaction is checked in the page's own log.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliCdpActionDesktopTests : IDisposable
{
    private const string Window = "window[process=\"msedge.exe\", name^=\"Uix Web Actions\"] >> ";
    private const string Secret = "S3cr3t-Pa55-cdp";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-cdp-act", Guid.NewGuid().ToString("N"));
    private readonly WebTestServer _server = new();
    private readonly List<IDisposable> _resources = [];
    private readonly EdgeSession _edge;

    public CliCdpActionDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        try
        {
            _edge = EdgeSession.Launch(new EdgeLaunch([_server.Url("actions.html")], Width: 1100, Height: 900));
        }
        catch
        {
            _server.Dispose();
            throw;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var resource in Enumerable.Reverse(_resources))
        {
            resource.Dispose();
        }

        _edge.Dispose();
        _server.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AK_C4_page_events_click_type_select_focus_and_send_keys_in_the_background()
    {
        var daemon = await StartDaemonAsync([_server.Origin + "/", _server.OtherOrigin + "/"]);
        await using var client = await daemon.ConnectAsync();
        await WaitForPageAsync(client);
        await using var guard = await DesktopGuard.StartAsync();

        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"go\"]" }, "cdp.input");
        await LogAsync(client, "click go");
        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"go\"]", ClickCount = 2 }, "cdp.input");
        await LogAsync(client, "click go x2");
        await LogAsync(client, "dblclick go");
        await ActAsync(guard, client, UixMethods.ActionClick,
            new ClickParams { Selector = Window + "cdp::button[attr.id=\"go\"]", Button = MouseButton.Right, Modifiers = ["Ctrl"] }, "cdp.input");
        await LogAsync(client, "contextmenu go ctrl");
        await ActAsync(guard, client, UixMethods.ActionInvoke, new InvokeParams { Selector = Window + "cdp::button[attr.data-testid=\"sh-closed-btn\"]" }, "cdp.input");
        await LogAsync(client, "click sh-closed-btn");
        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"frame-btn\"]" }, "cdp.input");
        await LogAsync(client, "click frame-btn");
        await ActAsync(guard, client, UixMethods.ActionClick,
            new ClickParams { Selector = Window + "cdp::button[attr.id=\"oop-btn\"]", Modifiers = ["Ctrl"] }, "cdp.input");
        await LogAsync(client, "click oop-btn ctrl");
        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"far\"]" }, "cdp.input");
        await LogAsync(client, "click far");

        const string text = "Grüße äöü ß € 😀";
        var typed = await ActAsync(guard, client, UixMethods.ActionType, new TypeParams { Selector = Window + "cdp::input[attr.id=\"name\"]", Text = text }, "cdp.insertText");
        Assert.True(typed.Verified);
        await LogAsync(client, $"input name={text}");
        var appended = await ActAsync(guard, client, UixMethods.ActionType,
            new TypeParams { Selector = Window + "cdp::input[attr.id=\"name\"]", Text = "!", Replace = false }, "cdp.insertText");
        Assert.True(appended.Verified);
        await LogAsync(client, $"input name={text}!");
        Assert.True((await ActAsync(guard, client, UixMethods.ActionType,
            new TypeParams { Selector = Window + "cdp::input[attr.data-testid=\"sh-closed-in\"]", Text = "zu" }, "cdp.insertText")).Verified);
        await LogAsync(client, "input sh-closed-in=zu");
        Assert.True((await ActAsync(guard, client, UixMethods.ActionType,
            new TypeParams { Selector = Window + "cdp::input[attr.id=\"oop-in\"]", Text = "fremd" }, "cdp.insertText")).Verified);
        await LogAsync(client, "input oop-in=fremd");
        Assert.True((await ActAsync(guard, client, UixMethods.ActionType,
            new TypeParams { Selector = Window + "cdp::input[attr.id=\"frame-in\"]", Text = "nah" }, "cdp.insertText")).Verified);
        await LogAsync(client, "input frame-in=nah");
        Assert.True((await ActAsync(guard, client, UixMethods.ActionType,
            new TypeParams { Selector = Window + "cdp::div[attr.id=\"ce\"]", Text = "neu" }, "cdp.insertText")).Verified);
        await LogAsync(client, "input ce=neu");

        await ActAsync(guard, client, UixMethods.ActionSendKeys, new SendKeysParams { Selector = Window + "cdp::input[attr.id=\"name\"]", Keys = "Home Shift+End Delete" }, "cdp.input");
        await LogAsync(client, "key name Home");
        await LogAsync(client, "key name Delete");
        await LogAsync(client, "input name=");

        var select = await ActAsync(guard, client, UixMethods.ActionSelect, new SelectParams { Selector = Window + "cdp::select[attr.id=\"color\"]", ItemText = "blau" }, "cdp.selectOption");
        Assert.True(select.Verified);
        await LogAsync(client, "change color=blau");
        Assert.True((await ActAsync(guard, client, UixMethods.ActionSelect,
            new SelectParams { Selector = Window + "cdp::option[attr.id=\"multi-b\"]", Additive = true }, "cdp.selectOption")).Verified);
        await LogAsync(client, "change multi=a,b");

        var focus = await ActAsync(guard, client, UixMethods.ActionFocus, new FocusParams { Selector = Window + "cdp::textarea[attr.id=\"notes\"]" }, "cdp.focus");
        Assert.True(focus.Verified);
        await LogAsync(client, "focus notes");

        var covered = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "cdp::button[attr.id=\"covered\"]")}},"timeoutMs":500}""");
        Assert.Equal((UixErrorCodes.NotActionable, "occluded"), (ActionDaemon.Code(covered), ActionDaemon.Reason(covered)));
        var disabled = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "cdp::button[attr.id=\"off\"]")}},"timeoutMs":300}""");
        Assert.Equal("notEnabled", ActionDaemon.Reason(disabled));
        Assert.Equal(0, await CountAsync(client, "click overlay"));
        Assert.Equal(0, await CountAsync(client, "click off"));

        // A password field needs sensitiveInput: refused, and the text appears nowhere.
        var secret = await daemon.RawAsync(UixMethods.ActionType, $$"""{"selector":{{Json(Window + "cdp::input[attr.id=\"pw\"]")}},"text":"{{Secret}}"}""");
        Assert.Equal((UixErrorCodes.ActionDenied, "sensitiveTarget"), (ActionDaemon.Code(secret), ActionDaemon.Reason(secret)));
        Assert.DoesNotContain(Secret, secret.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(client, "input pw len=15"));
        Assert.DoesNotContain(text, daemon.Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, daemon.Audit(), StringComparison.Ordinal);
        // The page-log checks above put the typed text into selector.validate; the daemon never logs selector texts (they can carry
        // such text as well), so the text must not show up in its log either.
        Assert.DoesNotContain(text, daemon.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, daemon.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auto_wait_busy_page_secrets_and_origins()
    {
        var daemon = await StartDaemonAsync([_server.Origin + "/", _server.OtherOrigin + "/"], "--allow-sensitive-input");
        await using var client = await daemon.ConnectAsync();
        await WaitForPageAsync(client);
        await using var guard = await DesktopGuard.StartAsync();

        // AK-W1 for cdp: the delayed button becomes enabled 800 ms after "arm".
        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"arm\"]" }, "cdp.input");
        var delayed = await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"delayed\"]", TimeoutMs = 5000 }, "cdp.input");
        Assert.True(delayed.WaitedMs >= 300, $"waited only {delayed.WaitedMs} ms");
        await LogAsync(client, "click delayed");

        // With sensitiveInput the password goes in; the page logs only its length, the answer has no verification.
        var pw = await ActAsync(guard, client, UixMethods.ActionType, new TypeParams { Selector = Window + "cdp::input[attr.id=\"pw\"]", Text = Secret }, "cdp.insertText");
        Assert.Null(pw.Verified);
        await LogAsync(client, $"input pw len={Secret.Length}");
        Assert.DoesNotContain(Secret, daemon.Audit(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, daemon.Log, StringComparison.Ordinal);

        // A click whose handler blocks the renderer for 2.5 s: dispatched (no retry), only this page is busy, afterwards it answers again.
        var sw = Stopwatch.StartNew();
        var freeze = await client.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"freeze\"]" }, Ct);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.4), $"the click waited for the page ({sw.ElapsedMilliseconds} ms)");
        Assert.True(freeze.Executed);
        Assert.True(freeze.Dispatched);
        Assert.Contains("TargetBusy", freeze.Warnings);
        await LogAsync(client, "freeze done", TimeSpan.FromSeconds(10));
        Assert.Equal(1, await CountAsync(client, "click freeze"));
        await ActAsync(guard, client, UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"go\"]" }, "cdp.input");
        await LogAsync(client, "click go");

        // allowedOrigins covers the frame document too: a daemon that allows only the main origin refuses the cross-site frame.
        var narrow = await StartDaemonAsync([_server.Origin + "/"]);
        var oop = await narrow.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "cdp::button[attr.id=\"oop-btn\"]")}}}""");
        Assert.Equal((UixErrorCodes.ActionDenied, "originNotAllowed"), (ActionDaemon.Code(oop), ActionDaemon.Reason(oop)));
        await using var narrowClient = await narrow.ConnectAsync();
        Assert.True((await narrowClient.InvokeAsync<ActionResult>(UixMethods.ActionClick, new ClickParams { Selector = Window + "cdp::button[attr.id=\"go\"]" }, Ct)).Executed);
        await Wait.UntilAsync(() => CountAsync(client, "click go").GetAwaiter().GetResult() == 2, TimeSpan.FromSeconds(5), "second click on go");
        Assert.Equal(0, await CountAsync(client, "click oop-btn"));

        // The policy allows only cdp and semantic actions: the browser window itself (a UIA element) is refused, so is hardware.
        var uia = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window.TrimEnd(' ', '>'))}}}""");
        Assert.Equal((UixErrorCodes.ActionDenied, "techNotAllowed"), (ActionDaemon.Code(uia), ActionDaemon.Reason(uia)));
        var hardware = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":{{Json(Window + "cdp::button[attr.id=\"go\"]")}},"mode":"hardware"}""");
        Assert.Equal((UixErrorCodes.ActionDenied, "modeNotAllowed"), (ActionDaemon.Code(hardware), ActionDaemon.Reason(hardware)));
    }

    private async Task<ActionDaemon> StartDaemonAsync(IReadOnlyList<string> origins, params string[] options)
    {
        var policy = Path.Combine(_directory, $"policy-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(policy, JsonSerializer.Serialize(new
        {
            actions = new { techs = new[] { "cdp" }, modes = new[] { "semantic" }, allowedOrigins = origins },
        }), Ct);
        var daemon = await ActionDaemon.StartForTestBrowserAsync(_directory, policy, options);
        _resources.Add(daemon);
        return daemon;
    }

    /// <summary>Waits until the page and both frames are there (the page loads asynchronously; Chromium attaches OOPIFs late).</summary>
    private static async Task WaitForPageAsync(UixClient client)
    {
        foreach (var selector in new[] { "cdp::button[attr.id=\"go\"]", "cdp::button[attr.id=\"oop-btn\"]", "cdp::button[attr.id=\"frame-btn\"]", "cdp::input[attr.data-testid=\"sh-closed-in\"]" })
        {
            var deadline = Stopwatch.StartNew();
            while (await CountRawAsync(client, Window + selector) != 1)
            {
                Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(30), $"the test page did not show {selector} (last error: {s_lastError})");
                await Task.Delay(200, Ct);
            }
        }
    }

    private static async Task<ActionResult> ActAsync<T>(DesktopGuard guard, UixClient client, string method, T parameters, string expectedMethod)
        where T : notnull
    {
        var before = guard.Snapshot();
        var result = await client.InvokeAsync<ActionResult>(method, parameters, Ct);
        Assert.True(result.Executed, $"{method} was not executed");
        Assert.Equal((ActionMode.Semantic, expectedMethod), (result.Mode, result.Method));
        guard.AssertUnchanged(before, method, target: 0, strict: true);
        return result;
    }

    private static Task<int> CountAsync(UixClient client, string line) => CountRawAsync(client, Window + $"cdp::li[text={Quote(line)}]");

    /// <summary>A selector string literal.</summary>
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string? s_lastError;

    private static async Task<int> CountRawAsync(UixClient client, string selector)
    {
        try
        {
            return (await client.InvokeAsync<SelectorValidateResult>(UixMethods.SelectorValidate, new SelectorValidateParams { Text = selector, TimeoutMs = 5000 }, Ct)).Count;
        }
        catch (UixRpcException ex)
        {
            s_lastError = $"{ex.Code}: {ex.Message}";
            return 0; // the page is reloading or not there yet
        }
    }

    private static Task LogAsync(UixClient client, string line, TimeSpan? timeout = null) =>
        Wait.UntilAsync(() => CountAsync(client, line).GetAwaiter().GetResult() > 0, timeout ?? TimeSpan.FromSeconds(5), $"page log line '{line}'");

    private static string Json(string value) => JsonSerializer.Serialize(value);
}
