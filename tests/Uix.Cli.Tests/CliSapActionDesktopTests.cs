using System.Diagnostics;
using System.Text;
using Uix.Protocol;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;
using Uix.Tests.Shared.Sap;

namespace Uix.Cli.Tests;

/// <summary>
/// S30b end to end (SPEC-PHASE6 §11.8, AK-S4): the real <c>uix.exe</c> daemon with actions on a private pipe (<c>--exit-with</c>, no
/// hardware, policy <c>techs: ["sap"]</c>, only <c>Uix.TestApp.Sap.exe</c> allowed) drives the SAP-like test COM app through the
/// scripting members: <c>uix click/type/select/focus/send-keys</c>; the OK-code field is denied without the policy flag; a read-only
/// daemon answers dry runs and calls no action member; typed text is in no log.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliSapActionDesktopTests : IAsyncLifetime
{
    private const string Plain = "Klartext-4711-abc";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-cli-sap-actions", Guid.NewGuid().ToString("N"));
    private SapTestApp? _app;
    private ActionLogFile? _log;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        _log = new ActionLogFile(Path.Combine(_directory, "sap-actions.log"));
        _app = await SapTestApp.LaunchAsync(position: "180,180", actionLog: _log.Path, slowMs: 2500);
    }

    public ValueTask DisposeAsync()
    {
        _app?.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }

        return ValueTask.CompletedTask;
    }

    private SapTestApp App => _app!;

    private ActionLogFile Log => _log!;

    private string Sel(string inner) => $"{App.Window} >> sap::{inner}";

    private string Policy(string name, string json)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, json);
        return path;
    }

    private string SapPolicy(bool okCode = false) => Policy(
        okCode ? "sap-okcode.json" : "sap.json",
        $$$"""{"actions":{"allowedProcesses":["{{{ActionDaemon.SapProcess}}}"],"techs":["sap"],"modes":["semantic"]{{{(okCode ? ",\"sap\":{\"allowOkCode\":true}" : "")}}}}}""");

    /// <summary><c>uix.exe</c> with optional stdin (for <c>--text-stdin</c>).</summary>
    private static (int Exit, string Out, string Err) Run(string? stdin, params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
        }

        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), "uix.exe did not end");
        return (process.ExitCode, output.Result, error.Result);
    }

    [Fact]
    public async Task Click_type_select_focus_and_keys_reach_the_sap_app()
    {
        using var daemon = await ActionDaemon.StartForSapAsync(_directory, App.RotName, SapPolicy());
        var pipe = daemon.Pipe;

        var click = Run(null, "click", Sel("button[name=\"UIX-SAVE\"]"), "--pipe", pipe);
        Assert.True(click.Exit == 0, click.Out + click.Err + daemon.Log);
        await Log.WaitForAsync("press wnd[0]/usr/btnUIX-SAVE");

        var type = Run(Plain, "type", Sel("text-field[name=\"UIX-USER\"]"), "--text-stdin", "--json", "--pipe", pipe);
        Assert.True(type.Exit == 0, type.Out + type.Err);
        Assert.Contains("\"verified\":true", type.Out, StringComparison.Ordinal);
        await Log.WaitForAsync($"text wnd[0]/usr/txtUIX-USER len={Plain.Length}");

        Assert.Equal(0, Run(null, "select", Sel("combo-box[name=\"UIX-LANG\"]"), "--item", "English", "--pipe", pipe).Exit);
        await Log.WaitForAsync("key wnd[0]/usr/cmbUIX-LANG EN");
        Assert.Equal(0, Run(null, "select", Sel("radio-button[name=\"UIX-MODE2\"]"), "--pipe", pipe).Exit);
        await Log.WaitForAsync("select wnd[0]/usr/radUIX-MODE2");
        Assert.Equal(0, Run(null, "focus", Sel("ctext-field[name=\"UIX-PLANT\"]"), "--pipe", pipe).Exit);
        await Log.WaitForAsync("focus wnd[0]/usr/ctxtUIX-PLANT");
        Assert.Equal(0, Run(null, "send-keys", Sel("ctext-field[name=\"UIX-PLANT\"]"), "F4", "--pipe", pipe).Exit);
        await Log.WaitForAsync("vkey wnd[0] 4");

        // Not a named key: SAP has no semantic way, and the policy allows no hardware input.
        var chord = Run(null, "send-keys", Sel("ctext-field[name=\"UIX-PLANT\"]"), "Ctrl+A", "--json", "--pipe", pipe);
        Assert.Equal(4, chord.Exit);
        Assert.Contains("modeNotAllowed", chord.Out + chord.Err, StringComparison.Ordinal);

        Assert.DoesNotContain(Plain, daemon.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(Plain, File.ReadAllText(daemon.AuditPath), StringComparison.Ordinal);
        Assert.DoesNotContain(Plain, string.Join("\n", Log.Lines()), StringComparison.Ordinal);
        Assert.Empty(await App.ViolationsAsync());
    }

    [Fact]
    public async Task The_ok_code_field_is_denied_without_the_flag_and_a_round_trip_is_dispatched()
    {
        using (var daemon = await ActionDaemon.StartForSapAsync(_directory, App.RotName, SapPolicy()))
        {
            var denied = Run(null, "type", Sel("okcode-field"), "/nSE16", "--json", "--pipe", daemon.Pipe);
            Assert.Equal(4, denied.Exit);
            Assert.Contains("okCodeNotAllowed", denied.Out + denied.Err, StringComparison.Ordinal);

            var slow = await daemon.RawAsync(UixMethods.ActionClick, $$"""{"selector":"{{Sel("button[name=\"UIX-SLOW\"]").Replace("\"", "\\\"", StringComparison.Ordinal)}}"}""");
            var result = slow.GetProperty("result");
            Assert.True(result.GetProperty("executed").GetBoolean(), slow.ToString());
            Assert.Contains("TargetBusy", result.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
            await Log.WaitForAsync("press wnd[0]/usr/btnUIX-SLOW");
            await Task.Delay(2600, TestContext.Current.CancellationToken); // the round trip ends
        }

        Assert.DoesNotContain(Log.Lines(), l => l.Contains("okcd", StringComparison.Ordinal));

        using var allowed = await ActionDaemon.StartForSapAsync(_directory, App.RotName, SapPolicy(okCode: true));
        var typed = Run(null, "type", Sel("okcode-field"), "/nSE16", "--pipe", allowed.Pipe);
        Assert.True(typed.Exit == 0, typed.Out + typed.Err + allowed.Log);
        await Log.WaitForAsync("text wnd[0]/tbar[0]/okcd len=6");
        Assert.Empty(await App.ViolationsAsync());
    }

    [Fact]
    public async Task The_python_client_drives_sap_and_sees_the_denials()
    {
        PythonRunner.Require();
        using var daemon = await ActionDaemon.StartForSapAsync(_directory, App.RotName, SapPolicy());
        var script = Path.Combine(_directory, "sap_actions.py");
        File.WriteAllText(script, """
            import os, sys
            import uix
            window = os.environ["UIX_TEST_SAP_WINDOW"]
            client = uix.connect(autostart=False)
            try:
                r = client.select(window + ' >> sap::combo-box[name="UIX-LANG"]', "French")
                print("select", r.executed, r.method, r.verified)
                r = client.type_text(window + ' >> sap::text-field[name="UIX-USER"]', os.environ["UIX_SECRET_1"])
                print("type", r.executed, r.method, r.verified)
                try:
                    client.type_text(window + ' >> sap::okcode-field', "/nSE16")
                    print("okcode executed")
                except uix.ActionDeniedError as e:
                    print("okcode denied", e.reason)
            finally:
                client.close()
            """, new UTF8Encoding(false));
        var src = Path.Combine(PythonRunner.PackageDir, "src");
        var result = PythonRunner.Run(
            ["-c", $"import runpy, sys; sys.path.insert(0, r'{src}'); runpy.run_path(r'{script}', run_name='__main__')"],
            new Dictionary<string, string?> { ["UIX_PIPE"] = daemon.Pipe, ["UIX_TEST_SAP_WINDOW"] = App.Window, ["UIX_SECRET_1"] = Plain },
            workingDirectory: _directory, timeout: TimeSpan.FromSeconds(60));
        Assert.True(result.Exit == 0, result.Out + result.Err + daemon.Log);
        Assert.Equal(
            ["select True sap.setKey True", "type True sap.setText True", "okcode denied okCodeNotAllowed"],
            result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        await Log.WaitForAsync("key wnd[0]/usr/cmbUIX-LANG FR");
        await Log.WaitForAsync($"text wnd[0]/usr/txtUIX-USER len={Plain.Length}");
        Assert.DoesNotContain(Plain, result.Out + result.Err + daemon.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_only_daemon_answers_dry_runs_without_calling_an_action_member()
    {
        using var daemon = await ActionDaemon.StartForSapAsync(_directory, App.RotName, policyFile: null);
        var click = Run(null, "click", Sel("button[name=\"UIX-SAVE\"]"), "--pipe", daemon.Pipe);
        Assert.Equal(4, click.Exit);

        var dry = Run(null, "click", Sel("button[name=\"UIX-SAVE\"]"), "--dry-run", "--json", "--pipe", daemon.Pipe);
        Assert.Contains("sap.press", dry.Out, StringComparison.Ordinal);
        var type = Run(null, "type", Sel("password-field"), "x", "--dry-run", "--json", "--pipe", daemon.Pipe);
        Assert.Contains("sap.setText", type.Out, StringComparison.Ordinal);

        Assert.Empty(Log.Lines());
        Assert.Empty(await App.ViolationsAsync());
        Assert.True(await App.CallsAsync() > 0);
    }
}
