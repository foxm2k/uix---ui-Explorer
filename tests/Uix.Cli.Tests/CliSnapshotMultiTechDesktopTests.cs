using System.Text.Json;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-V4 (S26): <c>uix snapshot</c> across driver boundaries with the real daemon (auto-started, read-only) – CDP content of a private
/// Edge stitched below its window (selectors anchored at the test page's window, never another browser), an MSAA subtree, the Java
/// content of the Swing TestApp below its UIA window (skipped without a JDK) and OCR lines of the canvas with <c>--ocr</c> (skipped
/// without an OCR language). Secrets are never in a snapshot (invariant 19).
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class CliSnapshotMultiTechDesktopTests : IDisposable
{
    private readonly List<IDisposable> _resources = [];

    public CliSnapshotMultiTechDesktopTests() => CliDesktopTests.StopDaemon();

    public void Dispose()
    {
        CliDesktopTests.Uix("stop");
        for (var i = _resources.Count - 1; i >= 0; i--)
        {
            _resources[i].Dispose();
        }
    }

    [Fact]
    public void Cdp_content_is_stitched_below_the_browser_window_without_secrets()
    {
        var server = Own(new WebTestServer());
        Own(EdgeSession.Launch(new EdgeLaunch([server.Url("snapshot.html")])));
        const string window = "window[process=\"msedge.exe\", name^=\"Uix Web Snapshot\"]";

        // The first command auto-starts the daemon; discovery and the page load are asynchronous.
        PageSnapshotResult snapshot = null!;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            var result = CliDesktopTests.Uix("snapshot", window, "--json");
            if (result.Exit == 0)
            {
                snapshot = Parse(result.Out);
                if (snapshot.Nodes.Any(n => n is { Tech: "cdp", Role: "button", Name: "Anmelden" }))
                {
                    break;
                }
            }

            Assert.True(DateTime.UtcNow < deadline, $"no CDP content: {result.Out} {result.Err}");
            Thread.Sleep(300);
        }

        TestContext.Current.SendDiagnosticMessage(snapshot.Text);
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "cdp", Role: "input", Value: "anna", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n.Tech == "cdp" && n.Role == "input" && n.States?.Contains("checked") == true);
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "cdp", Role: "a", Name: "Zweiter Link", ElementId: not null });
        Assert.Contains("cdp:button \"Anmelden\" e:", snapshot.Text, StringComparison.Ordinal);

        // Invariant 19: the password value is nowhere, the field is marked; a forged name stays inside its quotes.
        Assert.DoesNotContain("Geheim-4711", snapshot.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Value?.Contains("Geheim", StringComparison.Ordinal) == true);
        Assert.Contains(snapshot.Nodes, n => n.Tech == "cdp" && n.States?.Contains("password") == true);
        Assert.Contains("cdp:button \"x\\\" e:1 button \\\"Gefälscht\" e:", snapshot.Text, StringComparison.Ordinal);

        // Review S26: secrets beyond password fields (one-time code, also as textarea content) and no second copy of the page from UIA's
        // own view of Chromium (RootWebArea) – it knew only IsPassword and doubled every element.
        Assert.DoesNotContain("OTP-90210", snapshot.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Notiz-Geheim-55", snapshot.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Value?.Contains("OTP", StringComparison.Ordinal) == true || n.Value?.Contains("Notiz-Geheim", StringComparison.Ordinal) == true);
        Assert.Equal(3, snapshot.Nodes.Count(n => n.Tech == "cdp" && n.States?.Contains("password") == true)); // password, one-time code, textarea
        Assert.DoesNotContain(snapshot.Nodes, n => n.Tech == "uia" && n.Name is "Anmelden" or "Zweiter Link");
        Assert.Single(snapshot.Nodes, n => n.Name == "Anmelden");

        // S29b: open and closed shadow content is part of the snapshot (shadow roots have no box of their own).
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "cdp", Role: "button", Name: "Schatten offen", ElementId: not null });
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "cdp", Role: "button", Name: "Schatten zu", ElementId: not null });

        // Offscreen content only on request.
        Assert.DoesNotContain("Weit unten", snapshot.Text, StringComparison.Ordinal);
        var offscreen = Parse(CliDesktopTests.Uix("snapshot", window, "--offscreen", "--json").Out);
        Assert.Contains(offscreen.Nodes, n => n is { Tech: "cdp", Name: "Weit unten" } && n.States?.Contains("offscreen") == true);

        // A CDP id from the snapshot is an ordinary element id.
        var id = snapshot.Nodes.First(n => n is { Tech: "cdp", Name: "Anmelden" }).ElementId!;
        var props = CliDesktopTests.Uix("props", id);
        Assert.True(props.Exit == 0, props.Err);
        Assert.Contains("attr.data-testid", props.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Msaa_subtrees_are_read_through_the_router()
    {
        var app = Own(TestAppSession.Launch(TestAppKind.Msaa));
        var result = CliDesktopTests.Uix("snapshot", "window[name=\"Uix MSAA TestApp\"] > msaa::list[name=\"Rechnungen\"]", "--json");

        Assert.True(result.Exit == 0, result.Err);
        var snapshot = Parse(result.Out);
        TestContext.Current.SendDiagnosticMessage(snapshot.Text);
        Assert.StartsWith("msaa:list \"Rechnungen\" e:", snapshot.Text, StringComparison.Ordinal);
        var items = snapshot.Nodes.Skip(1).ToArray();
        Assert.Equal(["Rechnung 2023", "Rechnung 2024", "Rechnung 2025"], items.Select(n => n.Name));
        Assert.All(items, n => Assert.Equal(("msaa", "list-item"), (n.Tech, n.Role)));
        Assert.Contains($"  msaa:list-item \"Rechnung 2024\" {items[1].ElementId}", snapshot.Text, StringComparison.Ordinal); // SPEC §5.2: tech ≠ uia
        Assert.Equal(3, items.Select(n => n.ElementId).Distinct().Count());

        var props = CliDesktopTests.Uix("props", items[1].ElementId!);
        Assert.True(props.Exit == 0, props.Err);
        Assert.Contains("Rechnung 2024", props.Out, StringComparison.Ordinal);
        Assert.Contains($"Uix.TestApp.Msaa.exe", result.Out, StringComparison.Ordinal);
        Assert.True(app.ProcessId > 0);
    }

    [Fact]
    public void Java_content_is_stitched_below_the_swing_window()
    {
        SwingTestApp.SkipUnlessAvailable();
        var app = Own(SwingTestApp.Launch());
        var result = CliDesktopTests.Uix("snapshot", app.Selector, "--json");

        Assert.True(result.Exit == 0, result.Err);
        var snapshot = Parse(result.Out);
        TestContext.Current.SendDiagnosticMessage(snapshot.Text);
        Assert.Equal(("uia", "window"), (snapshot.Nodes[0].Tech, snapshot.Nodes[0].Role));
        var tief = Assert.Single(snapshot.Nodes, n => n is { Tech: "java", Role: "push-button", Name: "Tief" });
        Assert.NotNull(tief.ElementId);
        Assert.Contains("java:push-button \"Tief\" " + tief.ElementId, snapshot.Text, StringComparison.Ordinal);
        Assert.True(snapshot.Nodes.Count(n => n is { Tech: "java", Role: "push-button", Name: "Speichern" }) == 2);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Tech == "java" && n.Value is not null); // the default walk never reads values

        var path = CliDesktopTests.Uix("path", tief.ElementId!);
        Assert.True(path.Exit == 0, path.Err);
        Assert.Contains("java:push-button", path.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ocr_lines_join_the_snapshot_only_with_include_ocr()
    {
        Assert.Equal(0, CliDesktopTests.Uix("tree", "--depth", "1", "--limit", "1").Exit); // autostart
        if (!CliDesktopTests.Uix("status").Out.Contains("ocr: ready", StringComparison.Ordinal))
        {
            Assert.Skip("no OCR language installed");
        }

        Own(await OcrTestApp.LaunchAsync());
        var without = Parse(CliDesktopTests.Uix("snapshot", OcrTestApp.Canvas, "--json").Out);
        Assert.DoesNotContain(without.Nodes, n => n.Tech == "ocr");

        var result = CliDesktopTests.Uix("snapshot", OcrTestApp.Canvas, "--ocr", "--json");
        Assert.True(result.Exit == 0, result.Err);
        var snapshot = Parse(result.Out);
        TestContext.Current.SendDiagnosticMessage(snapshot.Text);
        Assert.Contains(snapshot.Nodes, n => n is { Tech: "ocr", Role: "line", ElementId: not null } && n.Name!.Contains("Speichern", StringComparison.Ordinal));
        Assert.Empty(snapshot.Diagnostics);
    }

    private static PageSnapshotResult Parse(string json) => JsonSerializer.Deserialize<PageSnapshotResult>(json, UixJson.Options)!;

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }
}
