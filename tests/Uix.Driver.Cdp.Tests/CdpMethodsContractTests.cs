using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Uix.Driver.Cdp.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// CLAUDE.md invariant 13 as a contract: the code names no CDP method outside the two tiers, the read tier contains nothing that
/// changes what the user sees or does, the action tier is used only by the action executor and only with a grant, the function
/// catalog is fixed word for word, and the connection refuses everything else before it reaches the wire (SPEC-PHASE4 §6.2).
/// </summary>
public sealed partial class CdpMethodsContractTests
{
    /// <summary>Every <c>"Domain.method"</c> string literal in the product code (all projects, not only the CDP driver).</summary>
    private static IEnumerable<(string File, string Method)> MethodLiterals()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (Match match in MethodLiteral().Matches(File.ReadAllText(file)))
            {
                yield return (Path.GetRelativePath(src, file), match.Groups[1].Value);
            }
        }
    }

    [Fact]
    public void Product_code_names_only_allowlisted_cdp_methods()
    {
        var methods = MethodLiterals().ToArray();
        Assert.Contains(methods, m => m.Method == CdpMethods.DomGetDocument); // the scan works
        var outside = methods
            .Where(m => !CdpMethods.Allowed.Contains(m.Method) && !CdpMethods.ActionAllowed.Contains(m.Method))
            .Where(m => !(m.File.EndsWith("CdpMethods.cs", StringComparison.Ordinal) &&
                          (CdpMethods.ForbiddenMethods.Contains(m.Method) || CdpMethods.ForbiddenPrefixes.Contains(m.Method))))
            .Where(m => !IsEventName(m.Method))
            .Select(m => $"{m.File}: {m.Method}")
            .ToArray();
        Assert.True(outside.Length == 0, "CDP methods outside the allowlist:" + Environment.NewLine + string.Join(Environment.NewLine, outside));
    }

    [Fact]
    public void Allowlist_contains_no_method_that_acts_on_the_page()
    {
        Assert.All(CdpMethods.Allowed, m =>
        {
            Assert.DoesNotContain(CdpMethods.ForbiddenDomains, d => m.StartsWith(d + ".", StringComparison.Ordinal));
            Assert.DoesNotContain(m, CdpMethods.ForbiddenMethods);
            Assert.DoesNotMatch(@"\.(navigate|reload|dispatch|insert|set(?!AutoAttach)|remove|close|create|focus|scroll|click|type|press|bring|crash|terminate|enable)", m);
        });
        Assert.All(CdpMethods.Allowed, m => Assert.True(CdpMethods.IsAllowed(m)));
    }

    /// <summary>Action-tier methods appear only in the CDP client (as literals) and in the action executor (S21a).</summary>
    [Fact]
    public void Only_the_action_executor_uses_the_action_tier()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var names = new[]
        {
            nameof(CdpMethods.InputDispatchMouseEvent), nameof(CdpMethods.InputDispatchKeyEvent), nameof(CdpMethods.InputInsertText),
            nameof(CdpMethods.DomFocus), nameof(CdpMethods.DomScrollIntoViewIfNeeded), nameof(CdpMethods.DomResolveNode),
            nameof(CdpMethods.RuntimeCallFunctionOn), nameof(CdpMethods.RuntimeReleaseObject),
        };
        var actions = Path.Combine("Uix.Driver.Cdp", "Actions") + Path.DirectorySeparatorChar;
        var users = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (File: Path.GetRelativePath(src, f), Text: File.ReadAllText(f)))
            .Where(f => names.Any(n => f.Text.Contains("CdpMethods." + n, StringComparison.Ordinal)) ||
                        CdpMethods.ActionAllowed.Any(m => f.Text.Contains('"' + m + '"', StringComparison.Ordinal)))
            .Select(f => f.File)
            .ToArray();
        Assert.Contains(users, f => f.StartsWith(actions, StringComparison.Ordinal)); // the scan works
        Assert.All(users, f => Assert.True(
            f.StartsWith(actions, StringComparison.Ordinal) || f.EndsWith("CdpMethods.cs", StringComparison.Ordinal),
            $"{f} uses action-tier CDP methods (only Uix.Driver.Cdp/Actions may)."));
    }

    /// <summary>
    /// Grants are issued and used only by the action executor: outside Uix.Driver.Cdp/Actions only their definitions exist
    /// (CdpMethods defines and checks, CdpBrowser issues and forwards, CdpConnection sends).
    /// </summary>
    [Fact]
    public void Only_the_action_executor_issues_and_uses_grants()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var cdp = Path.Combine(src, "Uix.Driver.Cdp");
        string[] tokens = [".Grant(", "new CdpActionGrant(", "SendActionAsync(", "PostActionAsync(", ".PostAsync(", "grant: "];
        var actions = "Actions" + Path.DirectorySeparatorChar;
        var users = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => f.StartsWith(cdp, StringComparison.Ordinal) || File.ReadAllText(f).Contains("CdpActionGrant", StringComparison.Ordinal))
            .Select(f => (File: Path.GetRelativePath(cdp, f), Text: File.ReadAllText(f)))
            .Where(f => tokens.Any(t => f.Text.Contains(t, StringComparison.Ordinal)))
            .Select(f => f.File)
            .ToArray();
        Assert.Contains(users, f => f.StartsWith(actions, StringComparison.Ordinal)); // the scan works
        Assert.All(users, f => Assert.True(
            f.StartsWith(actions, StringComparison.Ordinal) || f is "CdpBrowser.cs" or "CdpConnection.cs" or "CdpMethods.cs",
            $"{f} issues or uses CdpActionGrant (only Uix.Driver.Cdp/Actions may)."));
    }

    /// <summary>The whole function catalog, word for word: a change here is a reviewed change of what Uix runs in a page.</summary>
    [Fact]
    public void Function_catalog_is_fixed_word_for_word()
    {
        const string selectOption =
            "function (additive) { const select = this.closest('select'); if (!select || this.disabled) { return false; } " +
            "if (!additive || !select.multiple) { for (const option of select.options) { if (option !== this) { option.selected = false; } } } " +
            "this.selected = true; select.dispatchEvent(new Event('input', { bubbles: true })); " +
            "select.dispatchEvent(new Event('change', { bubbles: true })); return this.selected; }";
        Assert.Equal(selectOption, CdpActionFunctions.SelectOption);
        Assert.Equal([selectOption], CdpActionFunctions.All);

        // Every functionDeclaration the product code sends comes from the catalog.
        var src = Path.Combine(RepoPaths.Root, "src");
        var lines = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("CdpMethods.cs", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select(l => (File: Path.GetFileName(f), Line: l)))
            .Where(l => l.Line.Contains("\"functionDeclaration\"", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Matches(@"\[""functionDeclaration""\] = CdpActionFunctions\.[A-Z][A-Za-z]+,", l.Line));
    }

    [Theory]
    [InlineData("Input.dispatchMouseEvent")]
    [InlineData("Input.dispatchKeyEvent")]
    [InlineData("Input.insertText")]
    [InlineData("DOM.focus")]
    [InlineData("DOM.scrollIntoViewIfNeeded")]
    [InlineData("DOM.resolveNode")]
    [InlineData("Runtime.callFunctionOn")]
    [InlineData("Runtime.releaseObject")]
    public void Action_methods_need_a_grant(string method)
    {
        Assert.False(CdpMethods.IsAllowed(method));
        Assert.True(CdpMethods.IsActionAllowed(method));
        var ex = Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, ValidParameters(method)));
        Assert.Contains("grant", ex.Message, StringComparison.Ordinal);

        using var grant = new CdpActionGrant("browser", ["S1"]);
        CdpMethods.EnsureAllowed(method, ValidParameters(method), grant, "S1");
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, ValidParameters(method), grant, "S2")); // another page
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, ValidParameters(method), grant, null));
        grant.Dispose();
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, ValidParameters(method), grant, "S1")); // revoked
    }

    [Theory]
    [InlineData("Page.navigate")]
    [InlineData("Page.reload")]
    [InlineData("Target.createTarget")]
    [InlineData("Target.closeTarget")]
    [InlineData("Browser.close")]
    [InlineData("Overlay.highlightNode")]
    [InlineData("Emulation.setDeviceMetricsOverride")]
    [InlineData("Input.dispatchDragEvent")]
    [InlineData("Input.dispatchTouchEvent")]
    [InlineData("Input.setIgnoreInputEvents")]
    [InlineData("Input.synthesizeTapGesture")]
    [InlineData("Input.imeSetComposition")]
    [InlineData("DOM.setAttributeValue")]
    [InlineData("DOM.removeNode")]
    [InlineData("Runtime.compileScript")]
    public void Forbidden_methods_are_refused_even_with_a_grant(string method)
    {
        using var grant = new CdpActionGrant("browser", ["S1"]);
        Assert.False(CdpMethods.IsActionAllowed(method));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, new JsonObject(), grant, "S1"));
    }

    [Fact]
    public void Action_parameters_are_limited_to_what_an_action_needs()
    {
        using var grant = new CdpActionGrant("browser", ["S1"]);
        void Refused(string method, JsonObject parameters) =>
            Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, parameters, grant, "S1"));

        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mouseWheel", ["x"] = 1, ["y"] = 1 });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["pointerType"] = "pen" });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["deltaX"] = 3 });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["button"] = "back" });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["button"] = "forward" });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["button"] = 1 });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["buttons"] = 8 });
        Refused(CdpMethods.InputDispatchMouseEvent, new JsonObject { ["type"] = "mousePressed", ["x"] = 1, ["y"] = 1, ["clickCount"] = 4 });
        CdpMethods.EnsureAllowed(CdpMethods.InputDispatchMouseEvent,
            new JsonObject { ["type"] = "mouseReleased", ["x"] = 1, ["y"] = 1, ["button"] = "right", ["buttons"] = 0, ["clickCount"] = 2, ["modifiers"] = 10 }, grant, "S1");
        Refused(CdpMethods.InputDispatchKeyEvent, new JsonObject { ["type"] = "keyDown", ["commands"] = new JsonArray("paste") });
        Refused(CdpMethods.InputDispatchKeyEvent, new JsonObject { ["type"] = "press" });
        Refused(CdpMethods.InputInsertText, new JsonObject { ["text"] = "x", ["replacementStart"] = 0 });
        Refused(CdpMethods.DomFocus, new JsonObject { ["nodeId"] = 3 });
        Refused(CdpMethods.DomResolveNode, new JsonObject { ["backendNodeId"] = 3, ["executionContextId"] = 1 });
        Refused(CdpMethods.RuntimeCallFunctionOn, new JsonObject { ["functionDeclaration"] = "function () { this.remove(); }", ["objectId"] = "o" });
        Refused(CdpMethods.RuntimeCallFunctionOn, new JsonObject { ["functionDeclaration"] = CdpActionFunctions.SelectOption + " ", ["objectId"] = "o" });
        Refused(CdpMethods.RuntimeCallFunctionOn, new JsonObject { ["functionDeclaration"] = CdpActionFunctions.SelectOption });
        Refused(CdpMethods.RuntimeCallFunctionOn, new JsonObject
        {
            ["functionDeclaration"] = CdpActionFunctions.SelectOption, ["objectId"] = "o", ["arguments"] = new JsonArray(new JsonObject { ["objectId"] = "other" }),
        });
        Refused(CdpMethods.RuntimeCallFunctionOn, new JsonObject
        {
            ["functionDeclaration"] = CdpActionFunctions.SelectOption, ["objectId"] = "o", ["awaitPromise"] = true,
        });
        CdpMethods.EnsureAllowed(CdpMethods.InputDispatchKeyEvent, new JsonObject { ["type"] = "rawKeyDown", ["key"] = "a", ["commands"] = new JsonArray("selectAll") }, grant, "S1");
    }

    private static JsonObject ValidParameters(string method) => method switch
    {
        CdpMethods.InputDispatchMouseEvent => new JsonObject { ["type"] = "mousePressed", ["x"] = 10.5, ["y"] = 20, ["button"] = "left", ["clickCount"] = 1 },
        CdpMethods.InputDispatchKeyEvent => new JsonObject { ["type"] = "keyDown", ["key"] = "a", ["text"] = "a" },
        CdpMethods.InputInsertText => new JsonObject { ["text"] = "hello" },
        CdpMethods.DomResolveNode => new JsonObject { ["backendNodeId"] = 5, ["objectGroup"] = "uix-action" },
        CdpMethods.RuntimeCallFunctionOn => new JsonObject
        {
            ["functionDeclaration"] = CdpActionFunctions.SelectOption, ["objectId"] = "o1", ["arguments"] = new JsonArray(new JsonObject { ["value"] = false }),
            ["returnByValue"] = true,
        },
        CdpMethods.RuntimeReleaseObject => new JsonObject { ["objectId"] = "o1" },
        _ => new JsonObject { ["backendNodeId"] = 5 },
    };

    [Theory]
    [InlineData("Input.dispatchMouseEvent")]
    [InlineData("Input.insertText")]
    [InlineData("Page.navigate")]
    [InlineData("Page.reload")]
    [InlineData("Overlay.highlightNode")]
    [InlineData("Emulation.setDeviceMetricsOverride")]
    [InlineData("DOM.setAttributeValue")]
    [InlineData("DOM.removeNode")]
    [InlineData("Runtime.callFunctionOn")]
    [InlineData("Target.createTarget")]
    [InlineData("Browser.close")]
    public void Forbidden_methods_are_refused(string method)
    {
        Assert.False(CdpMethods.IsAllowed(method));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(method, null));
    }

    [Fact]
    public void Runtime_evaluate_accepts_only_the_fixed_side_effect_free_expressions()
    {
        CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, Evaluate(CdpExpressions.ViewportMetrics));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, Evaluate("document.body.remove()")));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, Evaluate(CdpExpressions.ViewportMetrics, sideEffect: false)));
        var extra = Evaluate(CdpExpressions.ViewportMetrics);
        extra["awaitPromise"] = true;
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, extra));
        var noFlag = Evaluate(CdpExpressions.ViewportMetrics);
        noFlag.Remove("throwOnSideEffect");
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, noFlag));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.RuntimeEvaluate, null));
    }

    [Fact]
    public void Targets_are_attached_flat_and_never_paused()
    {
        CdpMethods.EnsureAllowed(CdpMethods.TargetSetAutoAttach, new JsonObject { ["autoAttach"] = true, ["waitForDebuggerOnStart"] = false, ["flatten"] = true });
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.TargetSetAutoAttach, new JsonObject { ["autoAttach"] = true, ["waitForDebuggerOnStart"] = true }));
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.TargetSetAutoAttach, new JsonObject { ["autoAttach"] = true }));
        CdpMethods.EnsureAllowed(CdpMethods.TargetAttachToTarget, new JsonObject { ["targetId"] = "T", ["flatten"] = true });
        Assert.Throws<CdpForbiddenException>(() => CdpMethods.EnsureAllowed(CdpMethods.TargetAttachToTarget, new JsonObject { ["targetId"] = "T" }));
    }

    [Fact]
    public async Task Connection_never_sends_a_forbidden_request()
    {
        var transport = new ScriptedTransport();
        await using var connection = new CdpConnection(transport);
        await Assert.ThrowsAsync<CdpForbiddenException>(() => connection.SendAsync("Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyDown" }, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<CdpForbiddenException>(() => connection.SendAsync(CdpMethods.RuntimeEvaluate, Evaluate("alert(1)"), cancellationToken: TestContext.Current.CancellationToken));
        using var grant = new CdpActionGrant("browser", ["S1"]);
        await Assert.ThrowsAsync<CdpForbiddenException>(() => connection.SendAsync(CdpMethods.InputInsertText, new JsonObject { ["text"] = "x" }, "S2", TestContext.Current.CancellationToken, grant));
        await Assert.ThrowsAsync<CdpForbiddenException>(() => connection.PostAsync(CdpMethods.DomGetDocument, null, "S1", grant));
        grant.Dispose();
        await Assert.ThrowsAsync<CdpForbiddenException>(() => connection.PostAsync(CdpMethods.InputInsertText, new JsonObject { ["text"] = "x" }, "S1", grant));
        Assert.Empty(transport.Sent);
    }

    private static JsonObject Evaluate(string expression, bool sideEffect = true) =>
        new() { ["expression"] = expression, ["returnByValue"] = true, ["throwOnSideEffect"] = sideEffect };

    /// <summary>Events the driver listens to (never sent).</summary>
    private static bool IsEventName(string name) => name is "Target.attachedToTarget" or "Target.detachedFromTarget";

    [GeneratedRegex("\"((?:Accessibility|Animation|Audits|Browser|CSS|CacheStorage|Console|DOM|DOMDebugger|DOMSnapshot|DOMStorage|Debugger|DeviceOrientation|Emulation|Fetch|HeadlessExperimental|IO|IndexedDB|Input|Inspector|LayerTree|Log|Memory|Network|Overlay|Page|Performance|Profiler|Runtime|Schema|Security|ServiceWorker|Storage|SystemInfo|Target|Tethering|Tracing|WebAudio|WebAuthn)\\.[a-z][A-Za-z]+)\"")]
    private static partial Regex MethodLiteral();
}
