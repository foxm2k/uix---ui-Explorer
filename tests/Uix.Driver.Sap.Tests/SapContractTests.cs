using System.Text.RegularExpressions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Sap.Com;
using Uix.Driver.Sap.Tests.Fakes;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests;

/// <summary>AK-S3 (S30a): diagnostics without COM, explicit use only, the member allowlist (invariant 26), vocabulary.</summary>
public sealed partial class SapContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_explicit_use_there_is_not_a_single_com_call()
    {
        using var h = new SapHarness();
        _ = h.Driver.Availability;
        _ = h.Driver.StatusDetail;
        Assert.True(h.Driver.Claims(SapHarness.MainHwnd, SapHarness.Pid, "SAP_FRONTEND_SESSION"));
        Assert.False(h.Driver.Claims(SapHarness.MainHwnd, SapHarness.Pid, "Chrome_WidgetWin_1"));

        // UIA-only selectors, a non-SAP window as host, a point outside SAP: no COM either.
        Assert.Single(await SapDriverTests.MatchAsync(h, "window[class=\"SAP_FRONTEND_SESSION\"]"));
        h.Platform.Add(0x7777, 99, "Notepad", "other.exe", new NodeBounds(2000, 0, 300, 300));
        Assert.Empty((await h.Driver.AttachAsync(new FakeNode("window").Hwnd(0x7777), Combinator.Descendant, Ct)).Candidates);
        Assert.Empty(await h.Driver.GetEntryRootsAsync(0x7777, Ct));
        Assert.Null(await h.Driver.FromPointAsync(2100, 100, Ct));

        Assert.Equal(0, h.Factory.TotalCalls);
        Assert.Empty(h.Factory.Created);
        Assert.False(h.Driver.PoolCreated);
        Assert.Equal(0, h.Driver.Diagnostics.Calls);

        // The first explicit use creates the lane and calls COM.
        Assert.Single(await SapDriverTests.MatchAsync(h, "window >> sap::okcode-field"));
        Assert.True(h.Factory.TotalCalls > 0);
        Assert.True(h.Driver.Diagnostics.Calls > 0);
    }

    [Fact]
    public void Driver_status_follows_the_diagnostics_table_without_com()
    {
        using var h = new SapHarness();
        Assert.True(h.Driver.Availability.IsReady);
        Assert.Contains("1 SAP process", h.Driver.StatusDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("asks the user", h.Driver.StatusDetail, StringComparison.Ordinal);

        h.Environment.Settings = new SapScriptingSettings(1, WarnOnAttach: true, WarnOnConnection: false);
        Assert.True(h.Driver.Availability.IsReady);
        Assert.Contains("SAP GUI asks the user on first access", h.Driver.StatusDetail, StringComparison.Ordinal);

        h.Environment.Settings = new SapScriptingSettings(0, false, false);
        Assert.False(h.Driver.Availability.IsReady);
        Assert.Contains("scripting is disabled on this client", h.Driver.Availability.Reason, StringComparison.Ordinal);

        h.Environment.Settings = new SapScriptingSettings(null, false, false);
        h.Environment.Processes.Clear();
        Assert.Equal("SAP Logon is not running", h.Driver.Availability.Reason);

        h.Environment.Installed = false;
        Assert.Equal("SAP GUI for Windows is not installed", h.Driver.Availability.Reason);
        Assert.Equal(0, h.Factory.TotalCalls);

        using var off = new SapDriver(new SapOptions { Enabled = false }, h.Factory, h.Environment, h.Platform);
        Assert.True(off.Status.Disabled);
        Assert.False(off.Availability.IsReady);
        Assert.False(off.Claims(SapHarness.MainHwnd, SapHarness.Pid, "SAP_FRONTEND_SESSION"));
    }

    [Fact]
    public void The_status_is_cached()
    {
        using var h = new SapHarness(new SapOptions { StatusCacheTime = TimeSpan.FromMinutes(1) });
        _ = h.Driver.Availability;
        var reads = h.Environment.Reads;
        for (var i = 0; i < 10; i++)
        {
            _ = h.Driver.Availability;
        }

        Assert.Equal(reads, h.Environment.Reads);
    }

    [Fact]
    public void Options_load_the_config_and_the_test_profile()
    {
        var dir = Directory.CreateTempSubdirectory("uix-sap-");
        try
        {
            var path = Path.Combine(dir.FullName, "config.json");
            File.WriteAllText(path, """{"drivers":{"sap":{"enabled":false,"other":1}}}""");
            var options = SapOptions.Load(path, testRot: "");
            Assert.False(options.Enabled);
            Assert.Contains(options.Warnings, w => w.Contains("drivers.sap.other", StringComparison.Ordinal));

            var test = SapOptions.Load(Path.Combine(dir.FullName, "missing.json"), testRot: "uix.sap.test");
            Assert.True(test.Enabled);
            Assert.True(test.TestProfile);
            Assert.Equal(["uix.sap.test"], test.RotNames);
            Assert.Equal([SapOptions.TestWindowClass], test.WindowClasses);
            Assert.Equal([SapOptions.TestProcessImage], test.ProcessImages);

            var defaults = SapOptions.Load(Path.Combine(dir.FullName, "missing.json"), testRot: "");
            Assert.Equal(["SAPGUI"], defaults.RotNames);
            Assert.Equal(["saplogon.exe", "saplgpad.exe"], defaults.ProcessImages);
            Assert.Equal(["SAP_FRONTEND_SESSION"], defaults.WindowClasses);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Allowlists_are_disjoint_from_the_forbidden_members()
    {
        foreach (var forbidden in SapFakeWorld.ForbiddenMembers.Concat(["SendCommandAsync", "OpenConnectionByConnectionString", "RecordFile", "RecordingIsActive"]))
        {
            Assert.True(SapMembers.IsForbidden(forbidden), forbidden);
            Assert.False(SapMembers.IsAllowed(forbidden, SapMemberUse.Read), forbidden);
            Assert.False(SapMembers.IsAllowed(forbidden, SapMemberUse.Action), forbidden);
        }

        Assert.DoesNotContain(SapMembers.Read, SapMembers.IsForbidden);
        Assert.DoesNotContain(SapMembers.Action, SapMembers.IsForbidden);
        Assert.DoesNotContain("Press", SapMembers.Read);
        Assert.DoesNotContain("SendVKey", SapMembers.Read);
        Assert.Contains("SendVKey", SapMembers.Action);
    }

    /// <summary>
    /// Every member name in the driver's code is a constant of <see cref="SapMembers"/>: no other string literal reaches IDispatch, and no
    /// forbidden name appears anywhere outside the forbidden list itself.
    /// </summary>
    [Fact]
    public void The_driver_names_scripting_members_only_through_the_allowlist()
    {
        var sources = Directory.GetFiles(Path.Combine(RepoPaths.Root, "src", "Uix.Driver.Sap"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(sources);
        var violations = new List<string>();
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            var isMemberList = file.EndsWith("SapMembers.cs", StringComparison.Ordinal);
            foreach (var forbidden in SapFakeWorld.ForbiddenMembers)
            {
                if (!isMemberList && Regex.IsMatch(text, $"\"{forbidden}\""))
                {
                    violations.Add($"{Path.GetFileName(file)}: \"{forbidden}\"");
                }
            }

            // Calls through the call wrapper take a SapMembers constant, never a literal.
            foreach (Match call in CallWithLiteral().Matches(text))
            {
                violations.Add($"{Path.GetFileName(file)}: {call.Value}");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Vocabulary_maps_types_and_checks_segments()
    {
        Assert.Equal("text-field", SapVocabulary.RoleOf("GuiTextField", null, 31));
        Assert.Equal("ctext-field", SapVocabulary.RoleOf("GuiCTextField", null, 32));
        Assert.Equal("password-field", SapVocabulary.RoleOf("GuiPasswordField", null, 33));
        Assert.Equal("okcode-field", SapVocabulary.RoleOf("GuiOkCodeField", null, 35));
        Assert.Equal("table-control", SapVocabulary.RoleOf("GuiTableControl", null, 80));
        Assert.Equal("grid-view", SapVocabulary.RoleOf("GuiShell", "GridView", 122));
        Assert.Equal("tree", SapVocabulary.RoleOf("GuiShell", "Tree", 122));
        Assert.Equal("shell", SapVocabulary.RoleOf("GuiShell", "Unknown", 122));
        Assert.Equal("modal-window", SapVocabulary.RoleOf("GuiModalWindow", null, 22));
        Assert.Equal("type-999", SapVocabulary.RoleOf("GuiSomethingNew", null, 999));

        var segment = SelectorParser.Parse("sap::text-field[name=\"X\"]").Ast!.Steps[0].Segment;
        Assert.DoesNotContain(SapVocabulary.Check(segment), d => d.IsError);
        var unknownKey = SelectorParser.Parse("sap::text-field[aid=\"X\"]").Ast!.Steps[0].Segment;
        Assert.Contains(SapVocabulary.Check(unknownKey), d => d.Code == DiagnosticCodes.UnknownKey);
        var unknownRole = SelectorParser.Parse("sap::edit").Ast!.Steps[0].Segment;
        Assert.Contains(SapVocabulary.Check(unknownRole), d => d.Code == DiagnosticCodes.UnknownRole);
        Assert.True(SapVocabulary.Vocabulary.IsInteractiveRole("password-field"));
        Assert.True(SapVocabulary.Vocabulary.IsInteractiveRole("cell"));
        Assert.False(SapVocabulary.Vocabulary.IsInteractiveRole("user-area"));
    }

    [Fact]
    public void Handles_have_stable_identities_per_screen()
    {
        var a = new SapHandle(SapHandleKind.Component, 7, 0x10, "/app/con[0]/ses[0]", "wnd[0]/usr/txtA", "SAPLX", 100);
        var b = a with { Screen = 200 };
        Assert.NotEqual(a.Identity, b.Identity);
        Assert.Equal(a.Identity, (a with { Window = 0x20 }).Identity); // the HWND is routing only
        Assert.EndsWith("#r3/COL", a.CellOf(3, "COL").Identity, StringComparison.Ordinal);
        Assert.EndsWith("#r3", a.RowOf(3).Identity, StringComparison.Ordinal);
        Assert.Equal(a, a.CellOf(3, "COL").Table);
        Assert.True((a with { Id = "wnd[1]" }).IsWindowObject);
        Assert.False(a.IsWindowObject);
    }

    [GeneratedRegex(@"\b(Get|Invoke|Act|Put|TryGet|GetString|GetInt|GetBool|GetObject)\([^,()]+,\s*""[A-Za-z]+""")]
    private static partial Regex CallWithLiteral();
}
