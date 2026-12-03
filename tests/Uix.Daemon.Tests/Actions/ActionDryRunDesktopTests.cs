using System.IO.Pipes;
using System.Text.Json;
using Uix.Client;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Daemon.Windows;
using Uix.Driver.Uia;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Actions;

/// <summary>
/// S19 against the real WPF TestApp: <c>dryRun</c> reads the UIA state (one cache request), plans the method and evaluates the
/// checks including the real hit test, and the real platform facts feed the guard. Nothing is executed (S19 has no executors).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class ActionDryRunDesktopTests : IAsyncDisposable
{
    private const string Window = "window[process=\"Uix.TestApp.Wpf.exe\"]";

    private readonly TestAppSession _app = TestAppSession.Launch();
    private readonly UiaDriver _driver = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-action-desktop", Guid.NewGuid().ToString("N"));
    private readonly List<(DaemonServer Server, Task Run)> _servers = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dry_run_plans_semantic_methods_from_the_uia_state()
    {
        var pipe = Start(ActionHarness.Allow("Uix.TestApp.Wpf.exe"));
        await using var client = await ConnectAsync(pipe);

        var click = await DryRunAsync<ClickParams>(client, UixMethods.ActionClick, new ClickParams { Selector = $"{Window} >> button[aid=\"ClickTargetButton\"]", DryRun = true });
        Assert.False(click.Executed);
        Assert.Null(click.Policy);
        Assert.Equal(ActionMode.Semantic, click.Mode);
        Assert.Equal("uia.invoke", click.Method);
        Assert.Equal("ClickTargetButton", click.Target.AutomationId);
        Assert.Equal(_app.ProcessId, click.Target.Pid);
        Assert.All(click.Checks, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));

        var toggle = await DryRunAsync<ClickParams>(client, UixMethods.ActionClick, new ClickParams { Selector = $"{Window} >> checkbox[aid=\"NewsletterCheckBox\"]", DryRun = true });
        Assert.Equal("uia.toggle", toggle.Method);

        var type = await DryRunAsync<TypeParams>(client, UixMethods.ActionType, new TypeParams { Selector = $"{Window} >> edit[aid=\"NameTextBox\"]", Text = "Ada", DryRun = true });
        Assert.Equal("uia.setValue", type.Method);
        Assert.Contains(type.Checks, c => c is { Name: "editable", Passed: true });

        var focus = await DryRunAsync<FocusParams>(client, UixMethods.ActionFocus, new FocusParams { Selector = $"{Window} >> edit[aid=\"NameTextBox\"]", DryRun = true });
        Assert.Equal("uia.setFocus", focus.Method);

        var item = await DryRunAsync<SelectParams>(client, UixMethods.ActionSelect, new SelectParams { Selector = $"{Window} >> list[aid=\"BigList\"] > listitem[name=\"Zeile 003\"]", DryRun = true });
        Assert.Equal("uia.selectionItem", item.Method);

        // Not a text field: type is not actionable, with the unmet check named.
        var raw = await RawAsync(pipe, UixMethods.ActionType, $$"""{"selector":"{{Escape(Window)}} >> button[aid=\"ClickTargetButton\"]","text":"x","dryRun":true,"timeoutMs":0}""");
        Assert.Contains("\"reason\":\"notEditable\"", raw);
    }

    [Fact]
    public async Task Hardware_plans_check_stability_and_the_real_hit_test()
    {
        var pipe = Start(ActionHarness.Allow("Uix.TestApp.Wpf.exe"));
        await using var client = await ConnectAsync(pipe);
        var right = await DryRunAsync<ClickParams>(client, UixMethods.ActionClick,
            new ClickParams { Selector = $"{Window} >> button[aid=\"ClickTargetButton\"]", Button = MouseButton.Right, DryRun = true });
        Assert.Equal(ActionMode.Hardware, right.Mode);
        Assert.Equal("sendInput.click", right.Method);
        Assert.Contains(right.Checks, c => c is { Name: "stable", Passed: true });
        Assert.Contains(right.Checks, c => c is { Name: "receivesEvents", Passed: true });

        // An offset outside the element is not a valid click point.
        var outside = await RawAsync(pipe, UixMethods.ActionClick,
            $$"""{"selector":"{{Escape(Window)}} >> button[aid=\"ClickTargetButton\"]","offset":{"x":-5,"y":-5},"dryRun":true,"timeoutMs":0}""");
        Assert.Contains("\"code\":-32011", outside);
    }

    [Fact]
    public async Task Real_platform_facts_decide_the_policy()
    {
        var readOnly = Start(ActionPolicy.Disabled);
        await using (var client = await ConnectAsync(readOnly))
        {
            var dry = await DryRunAsync<ClickParams>(client, UixMethods.ActionClick, new ClickParams { Selector = $"{Window} >> button[aid=\"ClickTargetButton\"]", DryRun = true });
            Assert.Equal("actionsDisabled", dry.Policy);
            Assert.Equal("uia.invoke", dry.Method);
            Assert.False(client.Server.ActionPolicy!.Enabled);
        }

        var other = Start(ActionHarness.Allow("Uix.TestApp.WinForms.exe"));
        await using (var client = await ConnectAsync(other))
        {
            var dry = await DryRunAsync<ClickParams>(client, UixMethods.ActionClick, new ClickParams { Selector = $"{Window} >> button[aid=\"ClickTargetButton\"]", DryRun = true });
            Assert.Equal("notAllowlisted", dry.Policy);
        }

        var raw = await RawAsync(other, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Window)}} >> button[aid=\"ClickTargetButton\"]"}""");
        using var error = JsonDocument.Parse(raw);
        var data = error.RootElement.GetProperty("error").GetProperty("data");
        Assert.Equal("notAllowlisted", data.GetProperty("reason").GetString());
        Assert.Equal("Uix.TestApp.Wpf.exe", data.GetProperty("process").GetString());

        // Allowed, but S19 has no executors: a real run stops before any dispatch.
        var allowed = Start(ActionHarness.Allow("Uix.TestApp.Wpf.exe"));
        var unsupported = await RawAsync(allowed, UixMethods.ActionClick, $$"""{"selector":"{{Escape(Window)}} >> button[aid=\"ClickTargetButton\"]"}""");
        Assert.Contains("\"reason\":\"unsupported\"", unsupported);
        Assert.Equal("Clicks: 0", _app.Window.FindFirstDescendant(cf => cf.ByAutomationId("ClickCounterText"))?.Name);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (server, run) in _servers)
        {
            server.RequestShutdown();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }

        _driver.Dispose();
        _app.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Start(ActionPolicy policy)
    {
        var pipe = $"uix.test.{Guid.NewGuid():N}";
        var audit = Path.Combine(_directory, $"{pipe}.log");
        var server = new DaemonServer(
            new DaemonServerOptions(pipe, "9.9.9-test", ["actions"]), new FakePickerPlatform(), new UiaElementService(_driver, new ElementRegistry()),
            actions: new ActionComposition(policy with { Audit = new ActionAuditOptions(audit) }, new WindowsActionPlatform(), [new UiaActionableDriver(_driver)]));
        _servers.Add((server, server.RunAsync(CancellationToken.None)));
        return pipe;
    }

    private static Task<UixClient> ConnectAsync(string pipe) =>
        UixClient.ConnectAsync(new UixClientOptions { ClientName = "dry-run-test", PipeName = pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);

    private static Task<ActionResult> DryRunAsync<T>(UixClient client, string method, T parameters)
        where T : notnull => client.InvokeAsync<ActionResult>(method, parameters, Ct);

    private static async Task<string> RawAsync(string pipe, string method, string paramsJson)
    {
        await using var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await raw.ConnectAsync(Ct);
        await DaemonRpcTests.SendLineAsync(raw, $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{paramsJson}}}""");
        return await DaemonRpcTests.ReadLineAsync(raw);
    }

    private static string Escape(string selector) => selector.Replace("\"", "\\\"", StringComparison.Ordinal);
}
