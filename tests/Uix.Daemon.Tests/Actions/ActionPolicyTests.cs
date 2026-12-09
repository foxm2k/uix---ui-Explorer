using System.Text.RegularExpressions;
using Uix.Daemon.Actions;
using Uix.Daemon.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests.Actions;

/// <summary>Policy loading (SPEC-PHASE4 §3.2/§3.3), the protected-process lists (§3.5) and the audit file (§3.6).</summary>
public sealed partial class ActionPolicyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-policy-tests", Guid.NewGuid().ToString("N"));

    public ActionPolicyTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void Configuration_alone_never_enables_actions()
    {
        var config = Write("config.json", """{"actions":{"allowedProcesses":["Uix.TestApp.Wpf.exe"]}}""");
        Assert.Same(ActionPolicy.Disabled, ActionPolicyLoader.Load(new ActionStartOptions(), config));

        // Action options without --allow-actions are a mistake, not silently ignored.
        Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowProcesses = ["a.exe"] }, config));
        Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { NoHardware = true }, config));
    }

    [Fact]
    public void Allow_actions_needs_a_non_empty_allowlist()
    {
        var empty = Write("config.json", """{"drivers":{"cdp":{"enabled":false}}}""");
        var ex = Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, empty));
        Assert.Contains("--allow-process", ex.Message);
        Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, Path.Combine(_directory, "missing.json")));
    }

    [Fact]
    public void File_values_load_and_flags_replace_them()
    {
        var config = Write("config.json", """
            {
              "drivers": { "cdp": { "enabled": true } },
              "actions": {
                "allowedProcesses": ["fake.exe", "C:\\Tools\\app.exe", "explorer.exe!"],
                "modes": ["semantic"],
                "techs": ["uia", "msaa"],
                "sensitiveInput": "allow",
                "defaultTimeoutMs": 1500,
                "restoreCursor": false,
                "flash": true,
                "allowedOrigins": ["http://127.0.0.1:"],
                "audit": { "path": null, "logText": true, "maxSizeMb": 2, "keep": 3 }
              }
            }
            """);
        var policy = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, config);
        Assert.True(policy.Enabled);
        Assert.Equal(["fake.exe", @"C:\Tools\app.exe", "explorer.exe!"], policy.AllowedProcesses.Select(p => p.Text));
        Assert.True(policy.AllowedProcesses[1].IsPath);
        Assert.True(policy.AllowedProcesses[2].Confirmed);
        Assert.Equal("explorer.exe", policy.AllowedProcesses[2].Pattern);
        Assert.Equal((true, false), (policy.AllowSemantic, policy.AllowHardware));
        Assert.Equal(["uia", "msaa"], policy.Techs);
        Assert.True(policy.AllowSensitiveInput);
        Assert.Equal(1500, policy.DefaultTimeoutMs);
        Assert.False(policy.RestoreCursor);
        Assert.Equal(new ActionAuditOptions(null, true, 2, 3), policy.Audit);

        var flags = ActionPolicyLoader.Load(
            new ActionStartOptions { AllowActions = true, AllowProcesses = ["other.exe"], NoActionFlash = true, AuditLog = Path.Combine(_directory, "a.log") },
            config);
        Assert.Equal(["other.exe"], flags.AllowedProcesses.Select(p => p.Text));
        Assert.False(flags.Flash);
        Assert.Equal(Path.Combine(_directory, "a.log"), flags.Audit.Path);
        Assert.Equal(["semantic"], flags.Modes);

        // Without hardware and without semantic nothing is left.
        var hardwareOnly = Write("hardware.json", """{"actions":{"allowedProcesses":["a.exe"],"modes":["hardware"]}}""");
        Assert.Contains("no mode", Assert.Throws<ActionPolicyException>(
            () => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true, NoHardware = true }, hardwareOnly)).Message);
    }

    [Fact]
    public void Ocr_is_a_known_tech_and_included_by_default()
    {
        // S25 (SPEC-PHASE5 §4.6): "techs" knows ocr; the default "all" includes it.
        var only = Write("ocr.json", """{"actions":{"allowedProcesses":["a.exe"],"techs":["ocr"]}}""");
        Assert.Equal(["ocr"], ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, only).Techs);
        var all = Write("all.json", """{"actions":{"allowedProcesses":["a.exe"]}}""");
        Assert.Contains("ocr", ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, all).Techs);
    }

    [Fact]
    public void Web_is_a_known_tech_that_needs_allowed_origins()
    {
        // S29a (SPEC-PHASE6 §8.3): naming web without allowedOrigins is refused at the start.
        var bare = Write("web.json", """{"actions":{"allowedProcesses":["msedge.exe"],"techs":["web"]}}""");
        Assert.Contains("allowedOrigins", Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, bare)).Message);

        var withOrigins = Write("web-origins.json", """{"actions":{"allowedProcesses":["msedge.exe"],"techs":["web"],"allowedOrigins":["http://localhost/"]}}""");
        var policy = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, withOrigins);
        Assert.Equal(["web"], policy.Techs);
        Assert.True(policy.TechsExplicit);
        Assert.Empty(policy.StartWarnings);

        // The default "all drivers" includes web since Phase 6: the start succeeds, the log warns, the guard denies web without origins.
        var all = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, Write("all.json", """{"actions":{"allowedProcesses":["a.exe"]}}"""));
        Assert.Contains("web", all.Techs);
        Assert.False(all.TechsExplicit);
        Assert.Contains("denied until actions.allowedOrigins", Assert.Single(all.StartWarnings), StringComparison.Ordinal);
        var allWithOrigins = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true },
            Write("all-origins.json", """{"actions":{"allowedProcesses":["a.exe"],"allowedOrigins":["http://localhost/"]}}"""));
        Assert.Contains("http://localhost/", Assert.Single(allWithOrigins.StartWarnings), StringComparison.Ordinal);

        // Explicit techs without web: no warning, nothing about web.
        var uia = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, Write("uia.json", """{"actions":{"allowedProcesses":["a.exe"],"techs":["uia"]}}"""));
        Assert.Empty(uia.StartWarnings);
        Assert.Empty(ActionPolicy.Disabled.StartWarnings);
    }

    [Fact]
    public void Sap_is_a_known_tech_and_the_ok_code_field_needs_its_own_flag()
    {
        // S30b (SPEC-PHASE6 §11.8).
        var only = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true },
            Write("sap.json", """{"actions":{"allowedProcesses":["saplogon.exe!"],"techs":["sap"]}}"""));
        Assert.Equal(["sap"], only.Techs);
        Assert.False(only.AllowSapOkCode);
        Assert.DoesNotContain("OK-code", only.DescribeScope(), StringComparison.Ordinal);
        var all = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, Write("all-sap.json", """{"actions":{"allowedProcesses":["a.exe"]}}"""));
        Assert.Contains("sap", all.Techs);
        Assert.False(all.AllowSapOkCode);

        var okCode = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true },
            Write("okcode.json", """{"actions":{"allowedProcesses":["saplogon.exe!"],"techs":["sap"],"sap":{"allowOkCode":true}}}"""));
        Assert.True(okCode.AllowSapOkCode);
        Assert.Contains("SAP OK-code field allowed", okCode.DescribeScope(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("saplogon.exe")]
    [InlineData("SAPLGPAD.EXE")]
    [InlineData("sapgui.exe")]
    public void Sap_logon_is_guarded(string name) =>
        Assert.Equal(ProcessProtection.Guarded, ProtectedProcesses.Classify(new ProcessFacts(5, name, null, 0x2000), new FakeActionPlatform(), 1234));

    [Theory]
    [InlineData("mstsc.exe")]
    [InlineData("MSRDC.EXE")]
    [InlineData("vmconnect.exe")]
    public void Remote_desktop_and_vm_clients_are_guarded(string name)
    {
        // S25: input there acts on another machine (SPEC-PHASE5 §4.6); only reachable with "!" in the allowlist.
        Assert.Equal(ProcessProtection.Guarded, ProtectedProcesses.Classify(new ProcessFacts(5, name, null, 0x2000), new FakeActionPlatform(), 1234));
    }

    [Theory]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"unknown":1}}""", "unknown key 'unknown'")]
    [InlineData("""{"actions":{"allowedProcesses":"a.exe"}}""", "array of strings")]
    [InlineData("""{"actions":{"allowedProcesses":["*.exe"]}}""", "wildcard")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"modes":["mouse"]}}""", "'mouse' is invalid")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"techs":["abap"]}}""", "unknown driver 'abap'")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"sap":{"allowOkCode":"yes"}}}""", "true or false")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"sap":{"okCode":true}}}""", "unknown key 'okCode'")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"sap":true}}""", "expected an object")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"techs":[]}}""", "at least one driver")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"sensitiveInput":"yes"}}""", "'yes' is invalid")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"defaultTimeoutMs":70000}}""", "0 to 60000")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"flash":"no"}}""", "true or false")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"allowedOrigins":["intranet"]}}""", "URL prefix")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"allowedOrigins":["http://u@intranet.example/"]}}""", "user info")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"audit":{"rotate":true}}}""", "unknown key 'rotate'")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"],"audit":{"keep":0}}}""", "1 to 100")]
    [InlineData("""{"actions":[]}""", "expected an object")]
    [InlineData("""{"actions":{"allowedProcesses":["a.exe"]""", "Cannot read")]
    public void Invalid_policies_stop_the_start(string json, string expected)
    {
        var config = Write("config.json", json);
        var ex = Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true }, config));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Policy_file_holds_only_the_actions_section()
    {
        var file = Write("policy.json", """{"actions":{"allowedProcesses":["a.exe"]}}""");
        var config = Write("config.json", """{"actions":{"allowedProcesses":["b.exe"]}}""");
        var policy = ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true, PolicyFile = file }, config);
        Assert.Equal(["a.exe"], policy.AllowedProcesses.Select(p => p.Text));

        var mixed = Write("mixed.json", """{"actions":{"allowedProcesses":["a.exe"]},"drivers":{}}""");
        Assert.Contains("unknown key 'drivers'",
            Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true, PolicyFile = mixed })).Message);
        Assert.Throws<ActionPolicyException>(() => ActionPolicyLoader.Load(new ActionStartOptions { AllowActions = true, PolicyFile = Path.Combine(_directory, "none.json") }));
    }

    [Fact]
    public void Process_rules_compare_names_or_full_paths_case_insensitively()
    {
        var name = ProcessRule.Parse("App.EXE", allowConfirmation: false);
        Assert.True(name.Matches("app.exe", @"D:\x\app.exe"));
        Assert.False(name.Matches("app2.exe", @"D:\x\app2.exe"));

        var path = ProcessRule.Parse(@"C:\Tools\App.exe", allowConfirmation: false);
        Assert.True(path.Matches("app.exe", @"c:\tools\app.exe"));
        Assert.False(path.Matches("app.exe", @"C:\Other\app.exe"));
        Assert.False(path.Matches("app.exe", null));

        Assert.Throws<ArgumentException>(() => ProcessRule.Parse("a.exe!", allowConfirmation: false));
        Assert.Throws<ArgumentException>(() => ProcessRule.Parse("  ", allowConfirmation: true));
        Assert.Throws<ArgumentException>(() => ProcessRule.Parse("a?.exe", allowConfirmation: true));
        Assert.Throws<ArgumentException>(() => ProcessRule.Parse(@"Tools\app.exe", allowConfirmation: true));
        Assert.Equal(@"C:\Tools\app.exe", ProcessRule.Parse(@"C:\Tools\.\sub\..\app.exe", allowConfirmation: true).Pattern);
    }

    /// <summary>The lists in the code are the lists in SPEC.md §11.5 (formerly SPEC-PHASE4 §3.5; contract test).</summary>
    [Fact]
    public void Protected_process_lists_match_the_specification()
    {
        var spec = File.ReadAllText(Path.Combine(RepoPaths.Root, "SPEC.md"));
        var section = spec[spec.IndexOf("### 11.5 Geschützte Prozesse", StringComparison.Ordinal)..spec.IndexOf("### 11.6", StringComparison.Ordinal)];
        var blockedText = section[section.IndexOf("**`blocked`**", StringComparison.Ordinal)..section.IndexOf("**`guarded`**", StringComparison.Ordinal)];
        var guardedText = section[section.IndexOf("**`guarded`**", StringComparison.Ordinal)..section.IndexOf("- Die Listen", StringComparison.Ordinal)];

        Assert.Equal(
            ExeNames(blockedText).Order(StringComparer.OrdinalIgnoreCase),
            ProtectedProcesses.Uix.Concat(ProtectedProcesses.Blocked).Append(ProtectedProcesses.WebViewHost).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(ExeNames(guardedText).Order(StringComparer.OrdinalIgnoreCase), ProtectedProcesses.Guarded.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Classification_covers_the_daemon_itself_and_inspector_webviews()
    {
        var platform = new FakeActionPlatform();
        var daemonPid = 1234;
        Assert.Equal(ProcessProtection.Blocked, ProtectedProcesses.Classify(new ProcessFacts(daemonPid, "renamed.exe", null, 0x2000), platform, daemonPid));
        Assert.Equal(ProcessProtection.Blocked, ProtectedProcesses.Classify(new ProcessFacts(5, "UIX.EXE", null, 0x2000), platform, daemonPid));
        Assert.Equal(ProcessProtection.Guarded, ProtectedProcesses.Classify(new ProcessFacts(5, "pwsh.exe", null, 0x2000), platform, daemonPid));
        Assert.Equal(ProcessProtection.None, ProtectedProcesses.Classify(new ProcessFacts(5, "msedgewebview2.exe", null, 0x2000), platform, daemonPid));

        // A cycle in the parent chain ends the walk.
        platform.Processes[8] = new ProcessFacts(8, "msedgewebview2.exe", null, 0x2000, ParentProcessId: 9);
        platform.Processes[9] = new ProcessFacts(9, "msedgewebview2.exe", null, 0x2000, ParentProcessId: 8);
        Assert.Equal(ProcessProtection.None, ProtectedProcesses.Classify(platform.Processes[8], platform, daemonPid));
    }

    [Fact]
    public void Audit_rotates_by_size_and_keeps_the_configured_number_of_files()
    {
        var path = Path.Combine(_directory, "logs", "actions.log");
        var audit = new ActionAudit(new ActionAuditOptions(path, MaxSizeMb: 1, Keep: 2), NullLog.Instance);
        var entry = new ActionAuditEntry
        {
            Time = DateTimeOffset.Now, Client = "t", Method = "action.click", DryRun = false, Outcome = "executed", DurationMs = 1,
            Selector = new string('s', 100_000),
        };
        for (var i = 0; i < 40; i++)
        {
            audit.Write(entry);
        }

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));
        Assert.False(File.Exists(path + ".3"));
        Assert.True(new FileInfo(path).Length <= 1024 * 1024 + 200_000);
        Assert.Equal("<redacted 5 chars>", ActionAuditEntry.Redacted("abcde"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static IEnumerable<string> ExeNames(string text) =>
        ExeName().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("`([A-Za-z0-9_.-]+\\.exe)`")]
    private static partial Regex ExeName();
}
