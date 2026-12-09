using Uix.Client;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Input;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Driver.Web.Tests.Desktop;

/// <summary>
/// The hardware part of AK-W6 (SPEC-PHASE6 §9, open since S29a): <c>sendKeys</c> over <c>web::</c> has no semantic path and goes
/// through <c>SendInput</c> (auto picks hardware), and explicit hardware clicks and typing reach the page as trusted input – in a private
/// Edge without DevTools. Only with <c>UIX_TEST_INPUT=1</c> (CLAUDE.md): the mouse and keyboard of this session are used for a few
/// seconds; before every test the user must have been idle for 5 s, physical input during a test fails it ("user interfered – rerun").
/// Allowlist = exactly the test Edge's executable, <c>techs: ["web"]</c>, <c>allowedOrigins</c> = the test server, selectors anchored at
/// the window "Uix Web Actions".
/// </summary>
[Trait("Category", "Desktop")]
[Trait("Category", "Input")]
[Collection(DesktopCollection.Name)]
public sealed class WebHardwareInputDesktopTests(ExtensionEdgeHardwareFixture fixture) : IClassFixture<ExtensionEdgeHardwareFixture>, IAsyncLifetime
{
    private static readonly TimeSpan RequiredIdle = TimeSpan.FromSeconds(5);

    private Win32UiThread? _ui;
    private UserInputWatch? _watch;
    private int _idleCount;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Target(string inner) => $"{fixture.Window} >> web::{inner}";

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("UIX_TEST_INPUT") != "1")
        {
            Assert.Skip("Hardware input tests run only with UIX_TEST_INPUT=1 (they use this session's mouse and keyboard).");
        }

        fixture.RequireBrowser();
        Assert.False(ForegroundControl.IsDesktopLocked(), "the session is locked");
        _ui = await Win32UiThread.StartAsync("Uix.Test.WebInputWatch");
        _watch = await UserInputWatch.StartAsync(_ui);
    }

    [Fact]
    public async Task Send_keys_over_web_go_through_send_input_into_the_page()
    {
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        // auto: sendKeys has no semantic path for web (SyntheticEvents would be untrusted) → hardware.
        var keys = await ActAsync<ActionResult>(UixMethods.ActionSendKeys,
            new SendKeysParams { Selector = Target("input[attr.id=\"name\"]"), Keys = "End Left Shift+Home Escape" /* Uix key names; the page logs DOM names */ });
        Assert.True(keys.Executed);
        Assert.Equal((ActionMode.Hardware, "sendInput.keys"), (keys.Mode, keys.Method));
        foreach (var entry in new[] { "key name End", "key name ArrowLeft", "key name Home shift", "key name Escape" })
        {
            await ExpectLogAsync(entry);
        }

        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    [Fact]
    public async Task Hardware_click_and_typing_reach_the_page_as_real_input()
    {
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;

        var click = await ActAsync<ActionResult>(UixMethods.ActionClick,
            new ClickParams { Selector = Target("button[attr.id=\"go\"]"), Mode = ActionMode.Hardware });
        Assert.True(click.Executed);
        Assert.Equal((ActionMode.Hardware, "sendInput.click"), (click.Mode, click.Method));
        Assert.DoesNotContain("SyntheticEvents", click.Warnings);
        await ExpectLogAsync("click go");

        const string text = "Hallo äöü";
        var typed = await ActAsync<ActionResult>(UixMethods.ActionType,
            new TypeParams { Selector = Target("input[attr.id=\"name\"]"), Text = text, Mode = ActionMode.Hardware });
        Assert.True(typed.Executed);
        Assert.Equal((ActionMode.Hardware, "sendInput.unicode"), (typed.Mode, typed.Method));
        await ExpectLogAsync($"input name={text}");

        // Never into the password field without --allow-sensitive-input, and the text never shows up in audit or daemon log.
        var secret = await Assert.ThrowsAsync<UixRpcException>(() => ActAsync<ActionResult>(UixMethods.ActionType,
            new TypeParams { Selector = Target("input[attr.id=\"pw\"]"), Text = "Hw-geheim-7", Mode = ActionMode.Hardware, TimeoutMs = 1000 }));
        Assert.Equal("sensitiveTarget", secret.ActionError?.Reason);
        var audit = File.Exists(fixture.AuditPath) ? await File.ReadAllTextAsync(fixture.AuditPath, Ct) : "";
        Assert.DoesNotContain("Hw-geheim-7", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(text, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Log.Lines, l => l.Contains("Hw-geheim-7", StringComparison.Ordinal) || l.Contains(text, StringComparison.Ordinal));

        AssertUndisturbed(start);
        Assert.Empty(KeyboardState.PressedKeys());
        Assert.Equal(cursor, ForegroundControl.CursorPosition());
    }

    public async ValueTask DisposeAsync()
    {
        if (_watch is not null)
        {
            await _watch.DisposeAsync();
        }

        _ui?.Dispose();
    }

    private async Task<T> ActAsync<T>(string method, object parameters)
    {
        await using var client = await fixture.ConnectAsync(Ct);
        try
        {
            return await client.InvokeAsync<T>(method, parameters, Ct);
        }
        catch (UixRpcException ex) when (_watch!.Count != _idleCount && ex.ActionError?.Reason != "sensitiveTarget")
        {
            Assert.Fail("user interfered – rerun (physical mouse or keyboard input during the test; the daemon stopped on purpose)");
            throw;
        }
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

    /// <summary>Waits (≤ 30 s) until no physical input arrived for 5 s; otherwise the test is skipped, nothing was sent.</summary>
    private async Task WaitForIdleAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (_watch!.IdleTime < RequiredIdle)
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Skip("The user was not idle for 5 s (mouse/keyboard in use) – nothing was sent; rerun with hands off.");
            }

            await Task.Delay(200, Ct);
        }

        _idleCount = _watch.Count;
    }

    private void AssertUndisturbed(int start) =>
        Assert.True(_watch!.Count == start, "user interfered – rerun (physical mouse or keyboard input during the test)");
}
