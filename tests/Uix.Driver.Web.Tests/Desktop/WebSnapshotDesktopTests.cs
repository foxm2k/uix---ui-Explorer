using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Mcp;
using Uix.Tests.Shared.Python;

namespace Uix.Driver.Web.Tests.Desktop;

/// <summary>
/// S29b E2E without any debugging port (SPEC-PHASE6 §10/§13): the real <c>uix.exe</c> (snapshot, annotated screenshot, validate,
/// generate, click/type/select), the Python client and <c>uix mcp</c> against the in-process daemon of the fixture over its private
/// pipe. The snapshot page holds secrets (password, one-time code as input and as textarea text) and a forged name; the extension never
/// reads a value, so no value of the page may appear anywhere. Actions are semantic only and limited to this Edge and the test server.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class WebSnapshotDesktopTests(ExtensionEdgeSnapshotFixture fixture) : IClassFixture<ExtensionEdgeSnapshotFixture>
{
    private static readonly string[] s_pageValues = ["anna", "Geheim-4711", "OTP-90210", "Notiz-Geheim-55", "Vorgabe-Text-31"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Web(string inner) => $"{fixture.Window} >> web::{inner}";

    private (int Exit, string Out, string Err) Uix(params string[] args)
    {
        var start = new ProcessStartInfo(RepoPaths.UixExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args.Concat(["--pipe", fixture.ClientPipe]))
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(60)), $"uix {string.Join(' ', args)} did not exit");
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    private static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, UixJson.Options)!;

    private static void AssertNoPageValue(string text)
    {
        foreach (var value in s_pageValues)
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_browser_has_no_debugging_port()
    {
        fixture.RequireBrowser();
        Assert.Equal(0, fixture.Browser!.Port);
        Assert.DoesNotContain(ProcessTable.Query("msedge.exe"), p =>
            p.CommandLine.Contains(fixture.Browser.ProfileDirectory, StringComparison.OrdinalIgnoreCase) &&
            p.CommandLine.Contains("--remote-debugging", StringComparison.Ordinal));
    }

    [Fact]
    public void Uix_snapshot_stitches_the_extension_view_below_the_browser_window_without_secrets()
    {
        fixture.RequireBrowser();
        var result = Uix("snapshot", fixture.Window, "--json");
        Assert.True(result.Exit == 0, result.Err);
        var snapshot = Parse<PageSnapshotResult>(result.Out);
        TestContext.Current.SendDiagnosticMessage(snapshot.Text);

        Assert.Contains("web:button \"Anmelden\" e:", snapshot.Text, StringComparison.Ordinal);
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "web", Role: "a", Name: "Zweiter Link", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "web", Role: "input" } && n.States?.Contains("checked") == true);
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "web", Role: "button", Name: "Schatten offen", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "web", Role: "button", Name: "Schatten zu", ElementId: not null });

        // Invariant 19: no value at all (the extension sends none), the three secret fields marked, the forged name stays quoted.
        Assert.All(snapshot.Nodes, n => Assert.Null(n.Value));
        AssertNoPageValue(result.Out);
        Assert.Equal(3, snapshot.Nodes.Count(n => n.Tech == "web" && n.States?.Contains("password") == true));
        Assert.Contains("web:button \"x\\\" e:1 button \\\"Gefälscht\" e:", snapshot.Text, StringComparison.Ordinal);

        // No second copy of the page from UIA's own view of Chromium (RootWebArea).
        Assert.Single(snapshot.Nodes, n => n.Name == "Anmelden");
        Assert.DoesNotContain(snapshot.Nodes, n => n.Tech == "uia" && n.Name is "Anmelden" or "Zweiter Link");

        // Offscreen content only on request.
        Assert.DoesNotContain("Weit unten", snapshot.Text, StringComparison.Ordinal);
        var offscreen = Uix("snapshot", fixture.Window, "--offscreen", "--json");
        Assert.Contains(Parse<PageSnapshotResult>(offscreen.Out).Nodes, n => n is { Tech: "web", Name: "Weit unten" } && n.States?.Contains("offscreen") == true);
    }

    [Fact]
    public async Task A_textarea_text_never_leaves_the_page_not_even_in_the_raw_view()
    {
        // S29b review: the content script sent a textarea's own text and the nodeValue of its text nodes (= its default value) since
        // S28. Read the extension's raw view of a non-sensitive textarea with default text through every read path.
        fixture.RequireBrowser();
        await using var client = await fixture.ConnectAsync(Ct);
        var textarea = Assert.Single((await client.SelectorValidateAsync(new SelectorValidateParams { Text = Web("textarea[attr.id=\"comment\"]") }, Ct)).Matches);
        var raw = await client.TreeChildrenAsync(new TreeChildrenParams { ElementId = textarea.ElementId, View = TreeView.Raw }, Ct);
        var props = await client.ElementPropertiesAsync(textarea.ElementId, Ct);
        var seen = JsonSerializer.Serialize(textarea, UixJson.Options) + JsonSerializer.Serialize(raw, UixJson.Options) + JsonSerializer.Serialize(props, UixJson.Options);
        Assert.DoesNotContain("Vorgabe-Text-31", seen, StringComparison.Ordinal);
        foreach (var node in await fixture.MatchAsync(" >> web::textarea[attr.id=\"comment\"]", Ct))
        {
            Assert.DoesNotContain("Vorgabe", node.GetAttribute("text") ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("Vorgabe", node.GetAttribute("name") ?? "", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Ids_from_the_snapshot_serve_generate_dry_runs_and_actions()
    {
        fixture.RequireBrowser();
        var snapshot = Parse<PageSnapshotResult>(Uix("snapshot", fixture.Window, "--json").Out);
        var login = snapshot.Nodes.Single(n => n is { Tech: "web", Role: "button", Name: "Anmelden" }).ElementId!;

        // generate: the unique web:: selector with the test id, anchored at the window.
        var generated = Uix("generate", login);
        Assert.True(generated.Exit == 0, generated.Err);
        Assert.Contains("web::button[attr.data-testid=\"login\"]", generated.Out, StringComparison.Ordinal);

        // dry run and execution by id: semantic through the extension, no debugging port involved.
        var dry = Uix("click", login, "--dry-run", "--json");
        Assert.True(dry.Exit == 0, dry.Out + dry.Err);
        Assert.Contains("\"executed\":false", dry.Out, StringComparison.Ordinal);
        var click = Uix("click", login, "--json");
        Assert.True(click.Exit == 0, click.Out + click.Err);
        Assert.Contains("SyntheticEvents", click.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Uix_screenshot_annotate_marks_visible_web_elements_without_secrets()
    {
        fixture.RequireBrowser();
        var file = Path.Combine(Path.GetTempPath(), $"uix-web-marks-{Guid.NewGuid():N}.png");
        try
        {
            var shot = Uix("screenshot", fixture.Window, "--annotate", "--out", file, "--json");
            Assert.True(shot.Exit == 0, shot.Err);
            Assert.True(new FileInfo(file).Length > 0);
            AssertNoPageValue(shot.Out);

            // The JSON line describes the written file (no image data): only the marks are read from it.
            using var document = JsonDocument.Parse(shot.Out);
            var marks = document.RootElement.GetProperty("marks").Deserialize<ScreenshotMark[]>(UixJson.Options)!;
            if (document.RootElement.TryGetProperty("occluded", out var occluded) && occluded.GetBoolean() && marks.Length == 0)
            {
                Assert.Skip("Another window covers the test browser: marks are only given to visible elements (WebSnapshotDaemonTests covers them).");
            }

            var login = Assert.Single(marks, m => m is { Tech: "web", Role: "button", Name: "Anmelden" });
            Assert.Equal($"e:{login.Label}", login.ElementId);
            Assert.DoesNotContain(marks, m => m.Name == "Weit unten");
            Assert.DoesNotContain(marks, m => m.Tech == "uia" && m.Name == "Anmelden");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Uix_validate_type_and_select_work_through_the_extension_and_secret_fields_stay_locked()
    {
        fixture.RequireBrowser();
        var validate = Uix("validate", Web("button[attr.data-testid=\"login\"]"));
        Assert.True(validate.Exit == 0, validate.Out + validate.Err);

        const string Typed = "Berta-77";
        var type = Uix("type", Web("input[attr.id=\"user\"]"), Typed, "--replace", "--json");
        Assert.True(type.Exit == 0, type.Out + type.Err);
        Assert.DoesNotContain(Typed, type.Out + type.Err, StringComparison.Ordinal);

        var select = Uix("select", Web("select[attr.id=\"lang\"]"), "--item", "English", "--json");
        Assert.True(select.Exit == 0, select.Out + select.Err);

        // The password field is sensitive and the daemon does not allow sensitive input: refused before anything is sent.
        var secret = Uix("type", Web("input[attr.id=\"secret\"]"), Typed, "--json");
        Assert.Equal(4, secret.Exit);
        Assert.DoesNotContain(Typed, secret.Out + secret.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(Typed, string.Join("\n", fixture.Log.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void The_python_client_snapshots_and_acts_over_web_without_a_debugging_port()
    {
        fixture.RequireBrowser();
        PythonRunner.Require();
        var script = Path.Combine(Path.GetTempPath(), $"uix-web-{Guid.NewGuid():N}.py");
        File.WriteAllText(script, $$"""
            import sys
            sys.path.insert(0, {{JsonSerializer.Serialize(Path.Combine(PythonRunner.PackageDir, "src"))}})
            import uix
            window = {{JsonSerializer.Serialize(fixture.Window)}}
            with uix.connect(autostart=False) as client:
                snapshot = client.snapshot(window)
                login = [n for n in snapshot.nodes if n.tech == "web" and n.role == "button" and n.name == "Anmelden"]
                assert len(login) == 1 and login[0].element_id, snapshot.text
                assert all(n.value is None for n in snapshot.nodes)
                assert sum(1 for n in snapshot.nodes if n.tech == "web" and "password" in (n.states or [])) == 3
                dry = client.click(login[0].element_id, dry_run=True)
                assert not dry.executed and dry.method, dry
                done = client.click(window + ' >> web::button[attr.data-testid="login"]')
                assert done.executed and "SyntheticEvents" in done.warnings, done
                shot = client.annotated_screenshot(window)
                # marks only for visible elements: another window may cover the test browser
                assert shot.occluded or any(m.tech == "web" and m.name == "Anmelden" for m in shot.marks), [(m.tech, m.name) for m in shot.marks]
                print("ok", len(snapshot.nodes), len(shot.marks))
            """);
        try
        {
            var result = PythonRunner.Run([script], new Dictionary<string, string?> { ["UIX_PIPE"] = fixture.ClientPipe });
            Assert.True(result.Exit == 0, result.Output);
            Assert.StartsWith("ok ", result.Out, StringComparison.Ordinal);
            AssertNoPageValue(result.Output);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Uix_mcp_lists_the_web_driver_in_the_drivers_line_and_reads_its_content()
    {
        fixture.RequireBrowser();
        await using var mcp = McpProcess.Start("--pipe", fixture.ClientPipe, "--no-autostart");
        await mcp.Client.InitializeAsync(Ct);
        Assert.Equal(14, (await mcp.Client.ListToolsAsync(Ct)).Length); // read-only tool set unchanged

        var roots = await mcp.Client.CallToolAsync("uix_tree_roots", ct: Ct);
        Assert.False(roots.IsError, roots.Text);
        var drivers = roots.Text.Split('\n').Single(l => l.StartsWith("Drivers: ", StringComparison.Ordinal));
        Assert.Contains("web ready", drivers, StringComparison.Ordinal);

        var validate = await mcp.Client.CallToolAsync("uix_selector_validate", new JsonObject { ["text"] = Web("button[attr.data-testid=\"login\"]") }, ct: Ct);
        Assert.False(validate.IsError, validate.Text);
        Assert.Contains("web", validate.Text, StringComparison.Ordinal);
        Assert.Empty(mcp.Client.WireViolations);
    }
}
