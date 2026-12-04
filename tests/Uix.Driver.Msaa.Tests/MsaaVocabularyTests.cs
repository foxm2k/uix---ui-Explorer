using System.Text.RegularExpressions;
using Uix.Core.Selectors;
using Uix.Driver.Msaa.Interop;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

public sealed class MsaaVocabularyTests
{
    [Theory]
    [InlineData(43, "push-button")]
    [InlineData(34, "list-item")]
    [InlineData(36, "outline-item")]
    [InlineData(10, "client")]
    [InlineData(9, "window")]
    [InlineData(41, "static-text")]
    [InlineData(64, "outline-button")]
    [InlineData(0x414, "heading")]
    [InlineData(0x401, "canvas")]
    [InlineData(0, "role-0")]
    [InlineData(999, "role-999")]
    public void Roles_are_the_english_role_system_names(int role, string expected) =>
        Assert.Equal(expected, MsaaVocabulary.RoleName(role));

    [Theory]
    [InlineData("Push Button", "push-button")]
    [InlineData("  my_custom::role ", "my-custom-role")]
    [InlineData("***", "role-unknown")]
    public void String_roles_are_canonicalised(string role, string expected) =>
        Assert.Equal(expected, MsaaVocabulary.RoleName(role));

    [Fact]
    public void An_ia2_only_role_replaces_the_msaa_role_but_an_ia2_system_role_does_not()
    {
        Assert.Equal("heading", MsaaVocabulary.EffectiveRole(41, null, 0x414));
        Assert.Equal("static-text", MsaaVocabulary.EffectiveRole(41, null, 41));
        Assert.Equal("static-text", MsaaVocabulary.EffectiveRole(41, null, null));
        Assert.Equal("custom-thing", MsaaVocabulary.EffectiveRole(0, "Custom Thing", null));
    }

    [Fact]
    public void Attributes_are_parsed_with_escapes_and_empty_values()
    {
        var attributes = MsaaVocabulary.ParseAttributes(@"id:save;data-testid:save\;button;empty:;Weird\:Name:a\,b\=c\\d;ID:dup;broken;");
        Assert.Equal(
            [new("id", "save"), new("data-testid", "save;button"), new("empty", ""), new("weird:name", @"a,b=c\d")],
            attributes);
        Assert.Empty(MsaaVocabulary.ParseAttributes(null));
        Assert.Empty(MsaaVocabulary.ParseAttributes(""));
        Assert.Equal([new("last", "x")], MsaaVocabulary.ParseAttributes("last:x"));
    }

    [Theory]
    [InlineData("id", true)]
    [InlineData("data-testid", true)]
    [InlineData("xml_roles", true)]
    [InlineData("weird:name", false)]
    [InlineData("1abc", false)]
    public void Only_identifier_attribute_names_are_addressable(string name, bool expected) =>
        Assert.Equal(expected, MsaaVocabulary.IsAddressable(name));

    [Fact]
    public void Vocabulary_knows_the_keys_and_the_attr_namespace()
    {
        var vocabulary = MsaaVocabulary.Vocabulary;
        Assert.True(vocabulary.IsKnownRole("push-button"));
        Assert.True(vocabulary.IsKnownRole("Heading"));
        Assert.True(vocabulary.IsKnownKey("childid"));
        Assert.True(vocabulary.IsKnownKey("attr.data-testid"));
        Assert.False(vocabulary.IsKnownKey("automationid"));
        Assert.Equal(["name", "value", "description", "class", "childid", "process"], vocabulary.Keys);
    }

    [Fact]
    public void Unknown_keys_are_errors_and_unknown_roles_warnings()
    {
        var segment = Assert.Single(SelectorParser.Parse("msaa::pushbutton[automationid=\"x\"]").Ast!.Steps).Segment;
        var diagnostics = MsaaVocabulary.Check(segment).ToArray();
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        var parsed = SelectorParser.Parse("msaa::push-button[name=\"OK\", attr.id, childid=\"2\"]");
        Assert.True(parsed.Success, parsed.Error?.Message);
        var good = Assert.Single(parsed.Ast!.Steps).Segment;
        Assert.Empty(MsaaVocabulary.Check(good));
    }

    [Fact]
    public void Child_ids_are_never_volatile()
    {
        Assert.False(MsaaVocabulary.IsVolatile("childid", "12345"));
        Assert.True(MsaaVocabulary.IsVolatile("name", "3f2a9c1e-77aa-4b1e-9d1c-0c2f9a6b1d2e"));
    }
}

public sealed class MsaaPathTests
{
    [Fact]
    public void Keys_name_window_root_steps_and_child_id()
    {
        var root = MsaaPath.ClientOf(0x1A2B);
        Assert.Equal("w1A2B/client", root.Key);
        Assert.True(root.IsRoot);
        var item = root.Child(2).Child(0).Simple(3);
        Assert.Equal("w1A2B/client/2/0#3", item.Key);
        Assert.Equal(root.Child(2).Child(0), item.Object);
        Assert.Equal([2, 0], item.StepIndices);
        Assert.Equal(["w1A2B/client", "w1A2B/client/2", "w1A2B/client/2/0", "w1A2B/client/2/0#3"], item.Prefixes().Select(p => p.Key));
        Assert.Equal("w5/window", MsaaPath.WindowObjectOf(5).Key);
        Assert.Equal(root.Child(1), MsaaPath.ClientOf(0x1A2B).Child(1)); // value equality (registry identity)
    }

    [Fact]
    public void Identity_prefers_the_ia2_unique_id_and_keeps_paths_for_roots_and_simple_elements()
    {
        var root = MsaaPath.ClientOf(0x10);
        var button = root.Child(0);
        Assert.Equal("w10/client", MsaaDriver.IdentityOf(root, new Ia2Info(43, 7, 0x10, null, 0), null));
        Assert.Equal("w10/ia2:-101", MsaaDriver.IdentityOf(button, new Ia2Info(43, -101, 0x10, null, 0), null));
        Assert.Equal("w20/ia2:5", MsaaDriver.IdentityOf(button, new Ia2Info(43, 5, 0x20, null, 0), null)); // IA2 names the window
        Assert.Equal("w10/client/0", MsaaDriver.IdentityOf(button, null, null));
        Assert.Equal("w10/ia2:-102#2", MsaaDriver.IdentityOf(root.Child(2).Simple(2), null, "w10/ia2:-102"));
        Assert.Equal("w10/client#6", MsaaDriver.IdentityOf(root.Simple(6), null, "w10/client"));
    }

    [Fact]
    public void Handles_are_equal_by_value()
    {
        var path = MsaaPath.ClientOf(0x10).Child(1);
        var a = new MsaaHandle(null, path, "w10/client/1", 7, "push-button", null);
        var b = new MsaaHandle(null, path, "w10/client/1", 7, "push-button", null);
        var c = new MsaaHandle(null, path, "w10/client/1", 8, "push-button", null);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        a.Release(); // unbound: nothing to give back
        Assert.True(a.IsReleased);
        Assert.False(a.IsBound);
    }
}

public sealed class MsaaOptionsTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"uix-msaa-{Guid.NewGuid():N}.json");

    [Fact]
    public void The_driver_is_enabled_unless_the_config_switches_it_off()
    {
        Assert.True(MsaaOptions.Load(_file).Enabled);
        File.WriteAllText(_file, """{ "drivers": { "msaa": { "enabled": false } } }""");
        Assert.False(MsaaOptions.Load(_file).Enabled);
        File.WriteAllText(_file, """{ "drivers": { "cdp": { "enabled": false } } }""");
        Assert.True(MsaaOptions.Load(_file).Enabled);
        File.WriteAllText(_file, "{ broken");
        var broken = MsaaOptions.Load(_file);
        Assert.True(broken.Enabled);
        Assert.Single(broken.Warnings);
    }

    [Fact]
    public void A_disabled_driver_is_unavailable_and_claims_nothing()
    {
        using var driver = new MsaaDriver(new MsaaOptions { Enabled = false });
        Assert.False(driver.Availability.IsReady);
        Assert.Contains("disabled", driver.StatusDetail, StringComparison.Ordinal);
        Assert.False(driver.Claims(0x1234, 4242, "Notepad"));
    }

    [Fact]
    public void Claims_are_pure_window_facts()
    {
        using var driver = new MsaaDriver();
        Assert.True(driver.Claims(0x1234, 4242, "UixMsaaTestApp"));
        Assert.False(driver.Claims(0x1234, Environment.ProcessId, "UixMsaaTestApp")); // never the daemon itself
        Assert.False(driver.Claims(0x1234, 4242, MsaaDriver.DesktopClass));
        Assert.False(driver.Claims(0, 4242, "X"));
        Assert.False(driver.HasLane(4242)); // claiming starts no worker (drivers load on demand, SPEC-PHASE3 §13)
    }

    public void Dispose() => File.Delete(_file);
}

/// <summary>
/// CLAUDE.md invariant 8 as a contract: the driver only calls getters. The methods that change the target are declared in the IA2
/// IDL transcription (vtable layout) and called only by the action executors (Phase 4), which a read-only daemon never creates –
/// never on a read path.
/// </summary>
public sealed partial class MsaaReadOnlyContractTests
{
    [Fact]
    public void Product_code_never_calls_a_method_that_changes_the_target()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var offenders = new List<string>();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Where(f => !f.EndsWith("Ia2Interfaces.cs", StringComparison.Ordinal))
                     .Where(f => !ActionExecutorFiles.Contains(Path.GetRelativePath(src, f).Replace(Path.DirectorySeparatorChar, '/'))))
        {
            scanned++;
            var text = File.ReadAllText(file);
            foreach (Match match in Mutating().Matches(text))
            {
                offenders.Add($"{Path.GetRelativePath(src, file)}: {match.Value}");
            }
        }

        Assert.True(scanned > 50);
        Assert.All(ActionExecutorFiles, f => Assert.True(File.Exists(Path.Combine(src, f)), f));
        Assert.True(offenders.Count == 0, "Calls that change an MSAA/IA2 target:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// The only product files allowed to change an MSAA target: action executors (S20: the WinForms default action, D2; S21b: the
    /// mutating <c>IAccessible</c> calls of <c>MsaaActionExecutor</c>).
    /// </summary>
    private static readonly string[] ActionExecutorFiles =
    [
        "Uix.Driver.Msaa/Actions/MsaaWindowDefaultAction.cs",
        "Uix.Driver.Msaa/Actions/MsaaActionCalls.cs",
    ];

    /// <summary>
    /// AK-G1 for MSAA (S21b): the mutating calls are reached only through the executor's lane work, never from the read paths or the
    /// actionable driver (which also serves read-only daemons and dry runs).
    /// </summary>
    [Fact]
    public void Mutating_msaa_calls_are_reachable_only_from_the_action_executor()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var users = new Dictionary<string, string[]>
        {
            ["MsaaActionCalls."] = ["Uix.Driver.Msaa/Actions/MsaaActionWork.cs"],
            ["MsaaActionWork."] = ["Uix.Driver.Msaa/Actions/MsaaActionExecutor.cs"],
            ["new MsaaActionExecutor("] = ["Uix.Daemon/Windows/WindowsActionExecutors.cs"],
            ["MsaaWindowDefaultAction."] = ["Uix.Daemon/Windows/WindowsActionExecutors.cs"],
        };
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var relative = Path.GetRelativePath(src, file).Replace(Path.DirectorySeparatorChar, '/');
            var text = File.ReadAllText(file);
            foreach (var (token, allowed) in users)
            {
                Assert.False(text.Contains(token, StringComparison.Ordinal) && !allowed.Contains(relative), $"{relative} uses {token}");
            }
        }
    }

    [Fact]
    public void The_scan_finds_mutating_calls()
    {
        Assert.Matches(Mutating(), "acc->accDoDefaultAction(child)");
        Assert.Matches(Mutating(), "Vtbl(acc)->put_accValue_27(acc, v, s)");
        Assert.Matches(Mutating(), "ia2.scrollTo(0)");
        Assert.Matches(Mutating(), "accSelect_22(");
        Assert.DoesNotMatch(Mutating(), "get_accName_11(acc");
    }

    [GeneratedRegex(@"\b(accDoDefaultAction|accSelect|put_accName|put_accValue|scrollTo|scrollToPoint|setSelection|setCaretOffset|setTextSelection|addSelection|removeSelection|setCurrentValue|doAction|replaceText|insertText|deleteText|cutText|pasteText|setAttributes)\w*\s*\(")]
    private static partial Regex Mutating();
}
