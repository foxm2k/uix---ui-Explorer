using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Daemon;
using Uix.Daemon.Actions;
using Uix.Driver.Web.Actions;
using Uix.Driver.Web.Tests.Fakes;
using Uix.Protocol.Bridge;

namespace Uix.Driver.Web.Tests;

/// <summary>
/// S29a unit tests of the web action pieces against the scripted extension: the session never sends <c>act.*</c> for a read-only
/// daemon, the state for the planner, and how the executor maps every answer of the extension (nothing done / dispatched / failed).
/// </summary>
public sealed class WebActionTests : IAsyncDisposable
{
    private readonly List<FakeBrowser> _browsers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _browsers)
        {
            await browser.DisposeAsync();
        }
    }

    private async Task<FakeBrowser> BrowserAsync(bool actions)
    {
        var browser = FakeWebActionPage.Install(new FakeBrowser(new WebOptions
        {
            CommandTimeout = TimeSpan.FromMilliseconds(400),
            HitTestTimeout = TimeSpan.FromMilliseconds(400),
            ActionsEnabled = actions,
        }));
        _browsers.Add(browser);
        await browser.ConnectAsync();
        return browser;
    }

    private static async Task<WebNode> NodeAsync(FakeBrowser browser, string inner)
    {
        var parsed = Uix.Core.Selectors.SelectorEngine.Analyze($"{FakeWebActionPage.Window} >> web::{inner}", browser.Drivers);
        var matches = await Uix.Core.Selectors.SelectorMatcher.MatchAsync(parsed.Ast!, browser.Drivers, null, Ct);
        return Assert.IsType<WebNode>(Assert.Single(matches.Matches));
    }

    private static ActionPlan Semantic(string method) => new(ActionMode.Semantic, method);

    [Fact]
    public async Task Session_of_a_read_only_daemon_refuses_to_send_any_action()
    {
        var browser = await BrowserAsync(actions: false);
        var session = browser.Driver.Sessions.Single();
        var target = new BridgeTarget { TabId = 1, FrameId = 0, DocumentId = "D-main", Index = 5, TopDocumentId = "D-main", FrameUrl = "u", TopUrl = "u" };
        foreach (var method in BridgeMethods.ActionRequests)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ActAsync(method, new ActFocusParams { Target = target }, 1, TimeSpan.FromSeconds(1), Ct));
        }

        Assert.Empty(browser.Bridge.Calls);

        var withActions = (await BrowserAsync(actions: true)).Driver.Sessions.Single();
        await Assert.ThrowsAsync<ArgumentException>(() => withActions.ActAsync(BridgeMethods.DomSnapshot, new ActFocusParams { Target = target }, 1, TimeSpan.FromSeconds(1), Ct));
    }

    [Fact]
    public void Web_actions_need_an_enabled_policy_with_web_and_allowed_origins()
    {
        var on = new ActionPolicy { Enabled = true, AllowedProcesses = [ProcessRule.Parse("msedge.exe", true)], AllowedOrigins = ["http://localhost/"] };
        Assert.True(DaemonHost.WebActionsEnabled(on));
        Assert.False(DaemonHost.WebActionsEnabled(on with { AllowedOrigins = [] }));
        Assert.False(DaemonHost.WebActionsEnabled(on with { Techs = ["uia", "cdp"], TechsExplicit = true }));
        Assert.False(DaemonHost.WebActionsEnabled(ActionPolicy.Disabled));
    }

    [Fact]
    public async Task State_comes_from_the_frame_and_the_browser_side_urls_and_sendKeys_has_no_semantic_method()
    {
        var browser = await BrowserAsync(actions: false);
        var driver = new WebActionableDriver(browser.Driver);
        var frameButton = await NodeAsync(browser, "button[attr.id=\"frame-btn\"]");
        var state = await driver.ReadStateAsync(frameButton, new ActionRequest { Kind = ActionKind.Click }, Ct);
        Assert.Equal(("http://127.0.0.1/frame.html", "http://localhost/index.html", WebActionableDriver.ClickMethod, true),
            (state.DocumentUrl, state.PageUrl, state.SemanticMethod, state.SemanticTargetsPoint));
        Assert.Equal(FakeBrowser.ProcessId, state.ProcessId);

        var name = await NodeAsync(browser, "input[attr.id=\"name\"]");
        var keys = await driver.ReadStateAsync(name, new ActionRequest { Kind = ActionKind.SendKeys, Keys = KeyChordParser.Parse("Enter").Sequence }, Ct);
        Assert.Null(keys.SemanticMethod);
        Assert.True(keys.HardwarePossible);
        Assert.Equal(PlanFailureReason.NoSemanticEquivalent, ActionPlanner.Plan(new ActionRequest { Kind = ActionKind.SendKeys, Mode = ActionMode.Semantic, Keys = KeyChordParser.Parse("Enter").Sequence }, keys, true, true).Failure);

        // Sensitive from the snapshot flag or from the state read right now.
        var otp = await NodeAsync(browser, "input[attr.id=\"otp\"]");
        Assert.True((await driver.ReadStateAsync(otp, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Ct)).IsSensitive);
        browser.Bridge.State = _ => new DomStateResult { Found = true, Enabled = true, Editable = true, Sensitive = true };
        Assert.True((await driver.ReadStateAsync(name, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Ct)).IsSensitive);

        // An element the page no longer has is stale.
        browser.Bridge.State = _ => new DomStateResult { Found = false };
        await Assert.ThrowsAsync<ElementStaleException>(async () => await driver.ReadStateAsync(name, new ActionRequest { Kind = ActionKind.Click }, Ct));
        Assert.Empty(browser.Bridge.Actions);
    }

    [Theory]
    [InlineData(ActOutcome.Gone, "stale")]
    [InlineData(ActOutcome.Sensitive, "stale")]
    [InlineData(ActOutcome.NotVisible, "notVisible")]
    [InlineData(ActOutcome.Occluded, "occluded")]
    [InlineData(ActOutcome.NotEnabled, "notEnabled")]
    [InlineData(ActOutcome.NotEditable, "notEditable")]
    [InlineData(ActOutcome.Unsupported, "unsupported")]
    public async Task Outcomes_without_effect_become_the_matching_errors(ActOutcome outcome, string expected)
    {
        var browser = await BrowserAsync(actions: true);
        browser.Bridge.Act = (_, _) => new ActResult { Outcome = outcome };
        var executor = new WebActionExecutor(browser.Driver, _ => true);
        var node = await NodeAsync(browser, "input[attr.id=\"name\"]");
        var request = new ActionRequest { Kind = ActionKind.Type, Text = "geheim-1234" };
        var error = await Assert.ThrowsAnyAsync<Exception>(async () => await executor.ExecuteAsync(node, request, Semantic(WebActionableDriver.InsertTextMethod), Ct));
        var reason = error switch
        {
            ElementStaleException => "stale",
            ActionNotActionableException n => n.Reason,
            _ => error.GetType().Name,
        };
        Assert.Equal(expected, reason);
        Assert.DoesNotContain("geheim-1234", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(BridgeErrorCodes.DocumentChanged, "stale")]
    [InlineData(BridgeErrorCodes.TabGone, "stale")]
    [InlineData(BridgeErrorCodes.NotDelivered, "timeout")]
    [InlineData(BridgeErrorCodes.NoSiteAccess, "accessDenied")]
    [InlineData(BridgeErrorCodes.InvalidParams, "failed:False")]
    [InlineData(BridgeErrorCodes.Refused, "failed:True")]
    [InlineData(BridgeErrorCodes.Timeout, "dispatched")]
    public async Task Bridge_errors_say_whether_anything_happened(int code, string expected)
    {
        var browser = await BrowserAsync(actions: true);
        browser.Bridge.Act = (_, _) => throw new BridgeException(code, "page said no");
        var executor = new WebActionExecutor(browser.Driver, _ => true);
        var node = await NodeAsync(browser, "button[attr.data-testid=\"save\"]");
        string outcome;
        try
        {
            var result = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Semantic(WebActionableDriver.ClickMethod), Ct);
            outcome = result.Dispatched ? "dispatched" : "done";
            Assert.Contains(WebActionExecutor.TargetBusy, result.Warnings!);
        }
        catch (ElementStaleException)
        {
            outcome = "stale";
        }
        catch (ElementAccessDeniedException)
        {
            outcome = "accessDenied";
        }
        catch (TimeoutException)
        {
            outcome = "timeout";
        }
        catch (ActionFailedException ex)
        {
            outcome = $"failed:{ex.Partial}";
        }

        Assert.Equal(expected, outcome);
        Assert.Single(browser.Bridge.Actions); // never retried (invariant 17)
    }

    [Fact]
    public async Task A_hung_tab_gets_no_action_and_a_verify_mismatch_is_a_warning()
    {
        var browser = await BrowserAsync(actions: true);
        var executor = new WebActionExecutor(browser.Driver, _ => true);
        var node = await NodeAsync(browser, "input[attr.id=\"name\"]");

        browser.Bridge.Act = (_, _) => new ActResult { Outcome = ActOutcome.Done, Verified = false, Fallback = true };
        var result = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Semantic(WebActionableDriver.InsertTextMethod), Ct);
        Assert.Equal((false, (bool?)false), (result.Dispatched, result.Verified));
        Assert.Equal([WebActionExecutor.SyntheticEvents, WebActionExecutor.VerifyMismatch], result.Warnings);

        // A timeout marks the tab hung; the next action is not sent at all ("not responding", nothing done).
        browser.Bridge.ActHangs = true;
        var busy = await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Focus }, Semantic(WebActionableDriver.FocusMethod), Ct);
        Assert.True(busy.Dispatched);
        var sent = browser.Bridge.Actions.Count;
        Assert.True(browser.Driver.Sessions.Single().IsHung(1));
        await Assert.ThrowsAnyAsync<TimeoutException>(async () => await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Focus }, Semantic(WebActionableDriver.FocusMethod), Ct));
        Assert.Equal(sent, browser.Bridge.Actions.Count);
    }

    [Fact]
    public async Task The_executor_checks_allowed_origins_again_and_sends_the_approved_urls()
    {
        var browser = await BrowserAsync(actions: true);
        var node = await NodeAsync(browser, "button[attr.id=\"frame-btn\"]");
        var refused = new WebActionExecutor(browser.Driver, url => url?.StartsWith("http://localhost/", StringComparison.Ordinal) == true);
        await Assert.ThrowsAsync<ElementStaleException>(async () => await refused.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click }, Semantic(WebActionableDriver.ClickMethod), Ct));
        Assert.Empty(browser.Bridge.Actions);

        var executor = new WebActionExecutor(browser.Driver, _ => true);
        await executor.ExecuteAsync(node, new ActionRequest { Kind = ActionKind.Click, Button = ClickButton.Right, ClickCount = 2, Modifiers = KeyModifiers.Ctrl | KeyModifiers.Shift, Offset = new ActionPoint(15, 30) },
            Semantic(WebActionableDriver.ClickMethod), Ct);
        var click = (ActClickParams)browser.Bridge.Actions.Single().Params;
        Assert.Equal((ActButton.Right, 2, true, true, false), (click.Button, click.ClickCount, click.Ctrl, click.Shift, click.Alt));
        Assert.Equal((10.0, 20.0), (click.OffsetX!.Value, click.OffsetY!.Value)); // physical / devicePixelRatio 1.5
        Assert.Equal(("D-frame", "D-main", "http://127.0.0.1/frame.html", "http://localhost/index.html"),
            (click.Target.DocumentId, click.Target.TopDocumentId, click.Target.FrameUrl, click.Target.TopUrl));

        // The executor never types into a field the snapshot shows as sensitive unless the guard allowed a sensitive target.
        var pw = await NodeAsync(browser, "input[attr.id=\"pw\"]");
        await Assert.ThrowsAsync<ElementStaleException>(async () => await executor.ExecuteAsync(pw, new ActionRequest { Kind = ActionKind.Type, Text = "x" }, Semantic(WebActionableDriver.InsertTextMethod), Ct));
        Assert.Single(browser.Bridge.Actions);
    }
}
