using System.Text.Json.Nodes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-MC1 (d) end to end (S22): the real <c>uix.exe mcp --allow-actions --allow-process Uix.TestApp.Wpf.exe</c> against a real
/// private action daemon (<c>--no-hardware</c>, <c>--exit-with</c> the test host) that allows the WPF and the MSAA TestApp: the
/// WPF button is clicked, the MSAA TestApp lies outside the intersection and is refused with <c>ActionDenied</c>, and the
/// typed secret stays out of every result, log and the audit. A second MCP server without the flag still has 12 tools.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class McpActionDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string Msaa = "window[name=\"Uix MSAA Actions\"] >> ";
    private const string Secret = "S3cr3t-Mcp-Desktop";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-mcp-act", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public McpActionDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AK_MC1_actions_run_only_within_the_mcp_allowlist()
    {
        var wpfLog = new ActionLogFile(Path.Combine(_directory, "wpf.log"));
        var msaaLog = new ActionLogFile(Path.Combine(_directory, "msaa.log"));
        Own(TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{wpfLog.Path}\""));
        Own(TestAppSession.Launch(TestAppKind.Msaa, $"--actions --action-log \"{msaaLog.Path}\" --position 1400,140"));
        var daemon = Own(await ActionDaemon.StartAsync(_directory));

        await using (var readOnlyMcp = McpProcess.Start("--pipe", daemon.Pipe))
        {
            await readOnlyMcp.Client.InitializeAsync(Ct);
            Assert.Equal(12, (await readOnlyMcp.Client.ListToolsAsync(Ct)).Length);
        }

        await using var mcp = McpProcess.Start("--pipe", daemon.Pipe, "--allow-actions", "--allow-process", "Uix.TestApp.Wpf.exe", "--verbose");
        var client = mcp.Client;
        await client.InitializeAsync(Ct);
        Assert.Equal(18, (await client.ListToolsAsync(Ct)).Length);

        var click = await client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Wpf + "button[aid=\"InvokeButton\"]" }, ct: Ct);
        Assert.False(click.IsError, click.Text);
        Assert.Matches("""^Clicked e:\d+ button "Invoke me" \(Uix\.TestApp\.Wpf\.exe pid=\d+\): semantic, uia\.invoke""", click.Text);
        await wpfLog.WaitForAsync("click InvokeButton");

        var typed = await client.CallToolAsync("uix_type", new JsonObject { ["selector"] = Wpf + "edit[aid=\"TextInput\"]", ["text"] = Secret }, ct: Ct);
        Assert.False(typed.IsError, typed.Text);
        Assert.StartsWith($"Typed {Secret.Length} chars into e:", typed.Text);

        // The daemon allows the MSAA TestApp, this MCP server does not: the intersection refuses it.
        var outside = await client.CallToolAsync("uix_click", new JsonObject { ["selector"] = Msaa + "msaa::push-button[name=\"Ausführen\"]" }, ct: Ct);
        Assert.True(outside.IsError);
        Assert.StartsWith("ActionDenied (notAllowlisted, Uix.TestApp.Msaa.exe", outside.Text);
        await Task.Delay(300, Ct);
        Assert.DoesNotContain("click Ausführen", msaaLog.Lines());

        var sensitive = await client.CallToolAsync("uix_type", new JsonObject { ["selector"] = Wpf + "edit[aid=\"PasswordInput\"]", ["text"] = Secret }, ct: Ct);
        Assert.True(sensitive.IsError);
        Assert.StartsWith("ActionDenied (sensitiveTarget", sensitive.Text);

        await mcp.CloseInputAndWaitForExitAsync(TimeSpan.FromSeconds(10));
        var everything = string.Join("\n", client.Lines) + mcp.Stderr + daemon.Audit() + daemon.Log;
        Assert.DoesNotContain(Secret, everything, StringComparison.Ordinal);
        Assert.Empty(client.WireViolations);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }
}
