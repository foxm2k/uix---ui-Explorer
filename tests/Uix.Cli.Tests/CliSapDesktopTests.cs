using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Uix.Client;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Sap;

namespace Uix.Cli.Tests;

/// <summary>
/// S30 end to end with the real <c>uix.exe</c>: a read-only daemon on a private pipe with the SAP test profile (<c>UIX_SAP_TEST_ROT</c>,
/// no registry) and the SAP-like test COM app. <c>uix status</c> names the driver, <c>uix validate/generate/snapshot --pipe</c> read
/// <c>sap::</c> content, the strict hit test returns SAP elements, and the password never leaves the app.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliSapDesktopTests : IAsyncLifetime
{
    private SapTestApp? _app;
    private Process? _daemon;
    private readonly StringBuilder _log = new();
    private readonly string _pipe = $"uix.test.{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _app = await SapTestApp.LaunchAsync(position: "160,160");
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "daemon", "--pipe", _pipe, "--exit-with", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) })
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["UIX_SAP_TEST_ROT"] = _app.RotName;
        _daemon = Process.Start(start)!;
        _daemon.ErrorDataReceived += (_, e) =>
        {
            lock (_log)
            {
                _log.AppendLine(e.Data);
            }
        };
        _daemon.BeginErrorReadLine();
        var deadline = Stopwatch.StartNew();
        while (Run("status", "--pipe", _pipe).Exit != 0)
        {
            Assert.False(_daemon.HasExited, "the daemon ended: " + Log);
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(20), "the daemon did not come up");
            await Task.Delay(100, Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_daemon is not null)
        {
            if (!_daemon.HasExited)
            {
                _daemon.Kill();
                await _daemon.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }

            _daemon.Dispose();
        }

        _app?.Dispose();
    }

    private string Log
    {
        get
        {
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    private static CliDesktopTests.CliResult Run(params string[] args) => CliDesktopTests.Uix(args);

    private SapTestApp App => _app!;

    [Fact]
    public void Status_names_the_sap_driver_and_the_test_profile()
    {
        var status = Run("status", "--pipe", _pipe);
        Assert.Equal(0, status.Exit);
        Assert.Matches(@"drivers: [^;]*\bsap\b", status.Out);
        Assert.Contains("  sap: ready – ", status.Out, StringComparison.Ordinal);
        Assert.Contains("test profile", Log, StringComparison.Ordinal);
        Assert.Contains("sap driver: ", Log, StringComparison.Ordinal);
        Assert.Contains("actions: disabled (read-only)", status.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_generate_and_snapshot_read_sap_content_without_the_password()
    {
        var validate = Run("validate", $"{App.Window} >> sap::text-field[name=\"UIX-USER\"]", "--json", "--pipe", _pipe);
        Assert.True(validate.Exit == 0, validate.Out + validate.Err + Log);
        var match = JsonDocument.Parse(validate.Out).RootElement.GetProperty("matches")[0];
        Assert.Equal(("sap", "text-field", "UIX-USER"), (match.GetProperty("tech").GetString(), match.GetProperty("role").GetString(), match.GetProperty("aid").GetString()));
        var id = match.GetProperty("elementId").GetString()!;

        var generate = Run("generate", id, "--pipe", _pipe);
        Assert.True(generate.Exit == 0, generate.Out + generate.Err);
        var selector = generate.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        Assert.Contains("sap::", selector, StringComparison.Ordinal);
        Assert.Contains("UIX-USER", selector, StringComparison.Ordinal);
        Assert.Equal(0, Run("validate", selector, "--pipe", _pipe).Exit);

        Assert.Equal(2, Run("validate", $"{App.Window} >> sap::button[name=\"NOPE\"]", "--timeout", "500", "--pipe", _pipe).Exit);

        // The window object (wnd[0]) is transparent in selectors (SPEC-PHASE6 §11.4): the snapshot starts at the user area.
        var snapshot = Run("snapshot", $"{App.Window} > sap::user-area", "--pipe", _pipe);
        Assert.True(snapshot.Exit == 0, snapshot.Out + snapshot.Err);
        Assert.Contains("password-field", snapshot.Out, StringComparison.Ordinal);
        Assert.Contains("alice", snapshot.Out, StringComparison.Ordinal);
        Assert.Contains("Save", snapshot.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(SapFakeWorld.Secret, snapshot.Out + snapshot.Err + Log, StringComparison.Ordinal);

        // Set-of-Mark (S30b): marks for the interactive SAP elements, legend on stdout, never the password.
        var png = Path.Combine(Path.GetTempPath(), $"uix-sap-som-{Guid.NewGuid():N}.png");
        try
        {
            var annotated = Run("screenshot", $"{App.Window} > sap::user-area", "--annotate", "--out", png, "--pipe", _pipe);
            Assert.True(annotated.Exit == 0, annotated.Out + annotated.Err);
            Assert.True(new FileInfo(png).Length > 0);
            Assert.True(annotated.Out.Contains("sap:button \"Save\"", StringComparison.Ordinal), annotated.Out);
            Assert.DoesNotContain(SapFakeWorld.Secret, annotated.Out + annotated.Err + Log, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(png);
        }

        Assert.Empty(await App.ViolationsAsync());
    }

    [Fact]
    public async Task The_strict_hit_test_returns_sap_elements_and_the_window_names_sap_as_alternate()
    {
        await using var client = await UixClient.ConnectAsync(
            new UixClientOptions { ClientName = "cli-sap", PipeName = _pipe, AutoStart = false, ConnectTimeout = TimeSpan.FromSeconds(2) }, Ct);
        var rect = await App.RectAsync("wnd[0]/usr/txtUIX-USER");
        var hover = (await client.ElementFromPointAsync(rect.X + 4, rect.Y + 4, Ct)).Node; // supplement claim: UIA wins without a tech
        if (hover.Pid != App.ProcessId)
        {
            Assert.Skip("Another window covers the SAP TestApp.");
        }

        Assert.Equal("uia", hover.Tech);
        Assert.Contains("sap", hover.AlternateTechs ?? []);

        var hit = await client.ElementFromPointAsync(rect.X + 4, rect.Y + 4, "sap", Ct);
        Assert.Equal(("sap", "text-field", "UIX-USER"), (hit.Node.Tech, hit.Node.Role, hit.Node.AutomationId));

        var password = await App.RectAsync("wnd[0]/usr/pwdUIX-PASS");
        var secret = await client.ElementFromPointAsync(password.X + 4, password.Y + 4, "sap", Ct);
        Assert.Equal("password-field", secret.Node.Role);
        var properties = await client.ElementPropertiesAsync(secret.Node.ElementId, Ct);
        Assert.DoesNotContain(properties.Properties, p => (p.Value ?? "").Contains(SapFakeWorld.Secret, StringComparison.Ordinal));
        Assert.Empty(await App.ViolationsAsync());
    }
}
