using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Uix.Driver.Cdp.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Driver.Cdp.Tests;

/// <summary>
/// CLAUDE.md invariant 13 as a contract: the code names no CDP method outside the allowlist, the allowlist contains nothing that
/// changes what the user sees or does, and the connection refuses everything else before it reaches the wire.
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
            .Where(m => !CdpMethods.Allowed.Contains(m.Method))
            .Where(m => !(m.File.EndsWith("CdpMethods.cs", StringComparison.Ordinal) && CdpMethods.ForbiddenMethods.Contains(m.Method)))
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
        Assert.Empty(transport.Sent);
    }

    private static JsonObject Evaluate(string expression, bool sideEffect = true) =>
        new() { ["expression"] = expression, ["returnByValue"] = true, ["throwOnSideEffect"] = sideEffect };

    /// <summary>Events the driver listens to (never sent).</summary>
    private static bool IsEventName(string name) => name is "Target.attachedToTarget" or "Target.detachedFromTarget";

    [GeneratedRegex("\"((?:Accessibility|Animation|Audits|Browser|CSS|CacheStorage|Console|DOM|DOMDebugger|DOMSnapshot|DOMStorage|Debugger|DeviceOrientation|Emulation|Fetch|HeadlessExperimental|IO|IndexedDB|Input|Inspector|LayerTree|Log|Memory|Network|Overlay|Page|Performance|Profiler|Runtime|Schema|Security|ServiceWorker|Storage|SystemInfo|Target|Tethering|Tracing|WebAudio|WebAuthn)\\.[a-z][A-Za-z]+)\"")]
    private static partial Regex MethodLiteral();
}
