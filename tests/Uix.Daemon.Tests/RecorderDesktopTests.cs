using System.Text.Json;
using FlaUI.Core.AutomationElements;
using Uix.Client;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// AK-R1 (logic) against the real WPF action window: fake hooks deliver the user's input, everything else is real – UIA hit test,
/// classification (IsPassword, process facts, integrity level), field values and the selector generator. The typed text gets into
/// the field via UIA (what the user's keystrokes would have done); the recorder only sees the key count.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class RecorderDesktopTests : IAsyncDisposable
{
    private const string Secret = "Pw0rdGeheim";

    private readonly TestAppSession _app = TestAppSession.Launch(TestAppKind.Wpf, "--actions");
    private readonly UiaDriver _driver = new();
    private readonly FakeRecorderPlatform _hooks = new();
    private readonly StringWriter _logText = new();
    private readonly TextWriterLog _log;
    private readonly DaemonServer _server;
    private readonly Task _run;
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";

    public RecorderDesktopTests()
    {
        _log = new TextWriterLog(_logText);
        _server = new DaemonServer(
            new DaemonServerOptions(_pipe, "9.9.9-test", ["recorder"]), new FakePickerPlatform(), new UiaElementService(_driver, new ElementRegistry()), _log,
            actions: new ActionComposition(ActionPolicy.Disabled, new WindowsActionPlatform(), [new UiaActionableDriver(_driver)]),
            recorder: _hooks);
        _run = _server.RunAsync(CancellationToken.None);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _server.RequestShutdown();
        await _run.WaitAsync(TimeSpan.FromSeconds(10));
        _driver.Dispose();
        _app.Dispose();
        _log.Dispose();
    }

    private AutomationElement Find(string aid) =>
        _app.Window.FindFirstDescendant(cf => cf.ByAutomationId(aid)) ?? throw new InvalidOperationException($"{aid} not found");

    private void Click(string aid)
    {
        var r = Find(aid).BoundingRectangle;
        _hooks.Click(r.X + (r.Width / 2), r.Y + (r.Height / 2), afterMs: 700);
    }

    [Fact]
    public async Task AK_R1_a_recording_against_the_TestApp_gives_the_expected_steps_with_unique_selectors()
    {
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "recorder-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
        var notifications = new List<string>();
        client.RecorderStep += n => { lock (notifications) { notifications.Add(JsonSerializer.Serialize(n, UixJson.Options)); } };
        client.RecorderStepUpdated += n => { lock (notifications) { notifications.Add(JsonSerializer.Serialize(n, UixJson.Options)); } };
        await client.RecorderStartAsync(cancellationToken: Ct);

        Click("InvokeButton");
        Click("TextInput");
        _hooks.Type("Ada");
        Find("TextInput").Patterns.Value.Pattern.SetValue("Ada"); // what the keystrokes did
        Click("PasswordInput");
        _hooks.Type(Secret);
        _hooks.Key(0x0D);
        Click("ToggleCheck");
        await Wait.UntilAsync(() => { lock (notifications) { return notifications.Count >= 6; } }, TimeSpan.FromSeconds(10));
        var steps = (await client.RecorderStopAsync(Ct)).Steps;

        Assert.Equal(
            ["click InvokeButton", "click TextInput", "type TextInput", "click PasswordInput", "type PasswordInput", "sendKeys PasswordInput", "click ToggleCheck"],
            steps.Select(s => $"{Json(s.Kind)} {s.Target?.AutomationId}"));
        Assert.All(steps, s =>
        {
            Assert.NotNull(s.Selector);
            Assert.True(s.Unique, s.Selector);
            Assert.Null(s.Unverified);
            Assert.Contains($"aid=\"{s.Target!.AutomationId}\"", s.Selector, StringComparison.Ordinal);
        });
        Assert.Equal("Ada", steps[2].Text);
        Assert.True(steps[4].Redacted);
        Assert.Equal("sensitive", steps[4].RedactedReason);
        Assert.Null(steps[4].Text);
        Assert.Equal("Enter", steps[5].Keys);

        // Every selector finds exactly its element.
        foreach (var step in steps.DistinctBy(s => s.Selector))
        {
            var found = await client.InvokeAsync<SelectorValidateResult>(UixMethods.SelectorValidate, new SelectorValidateParams { Text = step.Selector!, TimeoutMs = 5000 }, Ct);
            Assert.Equal(1, found.Count);
        }

        string everything;
        lock (notifications)
        {
            everything = string.Join("\n", notifications) + JsonSerializer.Serialize(steps, UixJson.Options) + _logText;
        }

        Assert.DoesNotContain(Secret, everything, StringComparison.Ordinal);
        Assert.Equal(0, _hooks.Translations);
    }

    private static string Json(RecordedStepKind kind) => JsonSerializer.Serialize(kind, UixJson.Options).Trim('"');
}
