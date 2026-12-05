using FlaUI.Core.AutomationElements;
using Uix.Client;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;
using Uix.Platform.Windows.Input;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// AK-R1 with the real low-level hooks (SPEC-PHASE5 §6, <c>Category=Input</c>): marked <c>SendInput</c> against the own WPF action
/// window. Only in this in-process test daemon do the hooks accept input with <see cref="RecorderInputHooks.TestMarker"/>
/// (<c>uix.exe</c> has no such mode); unmarked injected input is ignored as always. Runs only with <c>UIX_TEST_INPUT=1</c>, after 5 s
/// without physical input, and reports a user's interference instead of a failure (CLAUDE.md, hardware input).
/// </summary>
[Trait("Category", "Desktop")]
[Trait("Category", "Input")]
[Collection(DesktopCollection.Name)]
public sealed class RecorderHookInputTests : IAsyncLifetime
{
    private static readonly TimeSpan RequiredIdle = TimeSpan.FromSeconds(5);

    private TestAppSession? _app;
    private UiaDriver? _driver;
    private Win32UiThread? _ui;
    private Win32UiThread? _watchUi;
    private UserInputWatch? _watch;
    private WindowsRecorderPlatform? _hooks;
    private DaemonServer? _server;
    private Task? _run;
    private InputThread? _input;
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("UIX_TEST_INPUT") != "1")
        {
            Assert.Skip("Hardware input tests run only with UIX_TEST_INPUT=1 (they use this session's mouse and keyboard).");
        }

        Assert.False(ForegroundControl.IsDesktopLocked(), "the session is locked");
        _app = TestAppSession.Launch(TestAppKind.Wpf, "--actions");
        _driver = new UiaDriver();
        _ui = await Win32UiThread.StartAsync("Uix.Test.RecorderUi");
        _watchUi = await Win32UiThread.StartAsync("Uix.Test.InputWatch");
        _watch = await UserInputWatch.StartAsync(_watchUi);
        _hooks = new WindowsRecorderPlatform(_ui, acceptTestMarker: true);
        _input = new InputThread();
        _server = new DaemonServer(
            new DaemonServerOptions(_pipe, "9.9.9-test", ["recorder"]), new FakePickerPlatform(), new UiaElementService(_driver, new ElementRegistry()),
            actions: new ActionComposition(ActionPolicy.Disabled, new WindowsActionPlatform(), [new UiaActionableDriver(_driver)]),
            recorder: _hooks);
        _run = _server.RunAsync(CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            _server.RequestShutdown();
            await _run!.WaitAsync(TimeSpan.FromSeconds(10));
        }

        if (_hooks is not null)
        {
            await _hooks.DisposeAsync();
        }

        if (_watch is not null)
        {
            await _watch.DisposeAsync();
        }

        _input?.Dispose();
        _ui?.Dispose();
        _watchUi?.Dispose();
        _driver?.Dispose();
        _app?.Dispose();
    }

    [Fact]
    public async Task AK_R1_marked_input_through_the_real_hooks_is_recorded_unmarked_injected_input_is_not()
    {
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "recorder-input-test", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
        await WaitForIdleAsync();
        var cursor = ForegroundControl.CursorPosition();
        var start = _watch!.Count;
        await client.RecorderStartAsync(cancellationToken: Ct);
        try
        {
            await ClickAsync("InvokeButton", marked: true);
            await ClickAsync("DuplicateA", marked: false); // injected without the marker: never recorded
            await ClickAsync("TextInput", marked: true);
            await KeysAsync([(0xA0, false), ('A', false), ('A', true), (0xA0, true), ('D', false), ('D', true), ('A', false), ('A', true)]);
            await KeysAsync([(0x0D, false), (0x0D, true)]);
            await ClickAsync("ToggleCheck", marked: true);
            await Task.Delay(600, Ct);
        }
        finally
        {
            await InjectAsync([InputBatches.MoveTo(cursor, ScreenCapture.VirtualScreen)], marked: false);
        }

        var steps = (await client.RecorderStopAsync(Ct)).Steps;
        Assert.True(_watch.Count == start, "user interfered – rerun (physical mouse or keyboard input during the test)");
        Assert.Equal(
            ["Click InvokeButton", "Click TextInput", "Type TextInput", "SendKeys TextInput", "Click ToggleCheck"],
            steps.Select(s => $"{s.Kind} {s.Target?.AutomationId}"));
        Assert.Equal("Ada", steps[2].Text);
        Assert.Equal("Enter", steps[3].Keys);
        Assert.All(steps, s => Assert.True(s.Unique, s.Selector));
    }

    private AutomationElement Find(string aid) =>
        _app!.Window.FindFirstDescendant(cf => cf.ByAutomationId(aid)) ?? throw new InvalidOperationException($"{aid} not found");

    private async Task ClickAsync(string aid, bool marked)
    {
        var r = Find(aid).BoundingRectangle;
        var point = new ScreenPoint(r.X + (r.Width / 2), r.Y + (r.Height / 2));
        await InjectAsync(InputBatches.Click(point, MouseButtonKind.Left, 1, InputModifiers.None, ScreenCapture.VirtualScreen), marked);
        await Task.Delay(700, Ct); // no double click
    }

    private async Task KeysAsync(IEnumerable<(int Vk, bool Up)> keys)
    {
        await InjectAsync(keys.Select(k => NativeInput.Key((ushort)k.Vk, k.Up)).ToArray(), marked: true);
        await Task.Delay(300, Ct);
    }

    private Task InjectAsync(IReadOnlyList<NativeInput> batch, bool marked) =>
        _input!.InvokeAsync(() => new InputInjector().Inject(batch, marked ? RecorderInputHooks.TestMarker : 0));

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
    }
}
