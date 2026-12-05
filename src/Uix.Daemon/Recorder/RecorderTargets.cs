using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Daemon.Actions;
using Uix.Daemon.Elements;
using Uix.Protocol.Dtos;
using FilterOp = Uix.Core.Selectors.FilterOp;

namespace Uix.Daemon.Recorder;

/// <summary>Why the text of a field is not recorded (<see cref="RecordedStep.RedactedReason"/>).</summary>
public static class RedactedReasons
{
    public const string Sensitive = "sensitive";
    public const string ProtectedProcess = "protectedProcess";
    public const string AccessDenied = "accessDenied";
    public const string Unclassified = "unclassified";
}

/// <summary>
/// The recorder's view of a target (SPEC-PHASE5 §6.4): whether its text may be recorded, and whether it is a field.
/// <see cref="Redaction"/> non-null = never record text for it.
/// </summary>
public sealed record TargetClass(string? Redaction, bool Editable, string? Process)
{
    public static TargetClass Unclassified { get; } = new(RedactedReasons.Unclassified, false, null);
}

/// <summary>
/// Classification, value reading and selector fallback for recorded targets. Uses the actionable drivers and process facts of the
/// action pipeline (the same rules as SPEC-PHASE4 §3.5/§3.6) but no allowlist: a recording works on a read-only daemon and never
/// executes anything (CLAUDE.md invariant 23).
/// </summary>
public sealed class RecorderTargets
{
    private readonly IElementService _elements;
    private readonly IActionPlatform? _platform;
    private readonly Dictionary<string, IActionableDriver> _drivers;
    private readonly ActionGuard _processes;
    private readonly int _daemonProcessId;

    public RecorderTargets(IElementService elements, IActionPlatform? platform, IReadOnlyList<IActionableDriver>? drivers, int? daemonProcessId = null)
    {
        _elements = elements ?? throw new ArgumentNullException(nameof(elements));
        _platform = platform;
        _drivers = (drivers ?? []).ToDictionary(d => d.Tech, StringComparer.OrdinalIgnoreCase);
        _daemonProcessId = daemonProcessId ?? Environment.ProcessId;
        _processes = new ActionGuard(ActionPolicy.Disabled, platform, _daemonProcessId);
    }

    /// <summary>Whether a click at a point belongs to a blocked process (Uix, the Inspector with its WebView2, sign-in UI): such clicks are ignored.</summary>
    public bool IsBlocked(int rootProcessId)
    {
        if (_platform is null || rootProcessId <= 0)
        {
            return false;
        }

        var facts = _platform.DescribeProcess(rootProcessId);
        return facts is not null && ProtectedProcesses.Classify(facts, _platform, _daemonProcessId) == ProcessProtection.Blocked;
    }

    /// <summary>
    /// Classifies a target: sensitive field, blocked or guarded process, higher integrity level, or not classifiable (no driver,
    /// no process facts, an error) – all of these mean no text. Only a target that passes every check may have its text recorded.
    /// </summary>
    public async Task<TargetClass> ClassifyAsync(string elementId, CancellationToken cancellationToken)
    {
        if (_platform is null)
        {
            return TargetClass.Unclassified;
        }

        INode node;
        ActionTargetState state;
        try
        {
            node = await _elements.ResolveNodeAsync(elementId, cancellationToken).ConfigureAwait(false);
            if (!_drivers.TryGetValue(node.Tech, out var driver))
            {
                return TargetClass.Unclassified;
            }

            state = await driver.ReadStateAsync(node, new ActionRequest { Kind = ActionKind.Type }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return TargetClass.Unclassified;
        }

        var processes = _processes.ResolveProcesses(state);
        var name = processes.Relevant?.ImageName ?? processes.Element?.ImageName;
        if (processes.Relevant is null)
        {
            return TargetClass.Unclassified with { Editable = state.IsEditable };
        }

        foreach (var process in new[] { processes.Relevant, processes.Element })
        {
            if (process is not null && ProtectedProcesses.Classify(process, _platform, _daemonProcessId) != ProcessProtection.None)
            {
                return new TargetClass(RedactedReasons.ProtectedProcess, state.IsEditable, name);
            }
        }

        foreach (var process in new[] { processes.Relevant, processes.Element })
        {
            if (process is not null && (process.IntegrityLevel is not { } level || level > _platform.DaemonIntegrity))
            {
                return new TargetClass(RedactedReasons.AccessDenied, state.IsEditable, name);
            }
        }

        if (state.IsSensitive || await IsSecretInWebAsync(node, cancellationToken).ConfigureAwait(false))
        {
            return new TargetClass(RedactedReasons.Sensitive, state.IsEditable, name);
        }

        return new TargetClass(null, state.IsEditable, name);
    }

    /// <summary>
    /// A UIA element in Chromium content may be a secret field that UIA does not mark (<c>autocomplete="one-time-code"</c>): ask the
    /// CDP driver about the DOM element at its centre when it is ready (best effort, short budget; UIA's <c>IsPassword</c> stays the baseline).
    /// </summary>
    private async Task<bool> IsSecretInWebAsync(INode node, CancellationToken cancellationToken)
    {
        const string Web = "cdp";
        if (!string.Equals(node.Tech, _elements.Drivers.DefaultTech, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(node.GetAttribute("fw"), "Chrome", StringComparison.OrdinalIgnoreCase)
            || node.Bounds is not { Width: > 0, Height: > 0 } bounds
            || !_elements.Drivers.TryGet(Web, out var cdp) || !cdp.Availability.IsReady
            || !_drivers.TryGetValue(Web, out var driver))
        {
            return false;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            var located = await _elements.FromPointAsync(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2), Web, strict: true, budget.Token)
                .ConfigureAwait(false);
            if (located is null)
            {
                return false;
            }

            var web = await _elements.ResolveNodeAsync(located.Node.ElementId, budget.Token).ConfigureAwait(false);
            var state = await driver.ReadStateAsync(web, new ActionRequest { Kind = ActionKind.Type }, budget.Token).ConfigureAwait(false);
            return state.IsSensitive;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The field's value (never of a sensitive field, <see cref="IActionableDriver.ReadValueAsync"/>).</summary>
    public async Task<FieldValue> ReadValueAsync(string elementId, CancellationToken cancellationToken)
    {
        try
        {
            var node = await _elements.ResolveNodeAsync(elementId, cancellationToken).ConfigureAwait(false);
            return _drivers.TryGetValue(node.Tech, out var driver)
                ? await driver.ReadValueAsync(node, cancellationToken).ConfigureAwait(false)
                : FieldValue.Unsupported;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return FieldValue.Unsupported;
        }
    }

    /// <summary>
    /// A selector built from a saved ancestor chain when the element vanished before its selector was generated (SPEC-PHASE5 §6.3,
    /// <c>unverified</c>): the top-level window and the element, each by automation id, else by name, joined with <c>&gt;&gt;</c>.
    /// <c>null</c> if the chain has nothing to anchor on.
    /// </summary>
    public static string? FromChain(IReadOnlyList<NodeSummary> chain, NodeSummary target, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(target);
        // The chain starts at the desktop; the first entry below it is the top-level window.
        var window = chain.Count >= 2 ? chain[1] : null;
        if (Segment(target) is not { } own)
        {
            return null;
        }

        if (window is not null && window.ElementId == target.ElementId)
        {
            return SelectorFormatter.Format(new SelectorAst([new Step(Combinator.Child, own)]), drivers);
        }

        // Without an anchorable window the element is searched below the desktop (a leading '>>').
        Step[] steps = window is not null && Segment(window) is { } top
            ? [new Step(Combinator.Child, top), new Step(Combinator.Descendant, own)]
            : [new Step(Combinator.Descendant, own)];
        return SelectorFormatter.Format(new SelectorAst(steps), drivers);
    }

    private static Segment? Segment(NodeSummary node)
    {
        var (key, value) = node.AutomationId is { Length: > 0 } aid ? ("aid", aid) : node.Name is { Length: > 0 } name ? ("name", name) : (null, null);
        if (key is null)
        {
            return null;
        }

        var filters = new[] { new Filter(key, FilterOp.Equals, value!, false, default, default, default) };
        var tech = string.Equals(node.Tech, "uia", StringComparison.OrdinalIgnoreCase) ? null : node.Tech;
        return new Segment(tech, node.Role, filters, null, default, default);
    }
}
