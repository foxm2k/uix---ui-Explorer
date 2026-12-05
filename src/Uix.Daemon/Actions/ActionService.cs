using System.Diagnostics;
using System.Runtime.CompilerServices;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Daemon.Elements;
using Uix.Daemon.Picker;
using Uix.Daemon.Selectors;
using Uix.Protocol;
using Uix.Protocol.Dtos;
using CoreActionCheck = Uix.Core.Actions.ActionCheck;
using CoreActionMode = Uix.Core.Actions.ActionMode;
using WireActionCheck = Uix.Protocol.Dtos.ActionCheck;
using WireActionMode = Uix.Protocol.Dtos.ActionMode;

namespace Uix.Daemon.Actions;

/// <summary>Who calls (for the guard and the audit).</summary>
/// <param name="ProcessId">Process at the other end of the pipe; <c>null</c> = unknown.</param>
public sealed record ActionCaller(int SessionId, string Name, int? ProcessId);

/// <summary>A validated <c>action.*</c> call (the RPC layer has checked the parameters).</summary>
public sealed record ActionCall
{
    /// <summary>Wire method, e.g. <c>action.click</c>.</summary>
    public required string Method { get; init; }

    public string? ElementId { get; init; }

    public string? Selector { get; init; }

    public int? TimeoutMs { get; init; }

    public bool DryRun { get; init; }

    /// <summary>The client's narrowing of the allowlist; <c>null</c> = none.</summary>
    public IReadOnlyList<ProcessRule>? Scope { get; init; }

    public required ActionRequest Request { get; init; }
}

/// <summary>Executors of a daemon with actions (S20+). A read-only daemon never creates them (CLAUDE.md invariant 8).</summary>
public interface IActionExecutors
{
    /// <summary>The semantic executor of a driver, <c>null</c> if it has none yet.</summary>
    IActionExecutor? Semantic(string tech);

    /// <summary>Hardware input (<c>SendInput</c>), <c>null</c> if not available.</summary>
    IActionExecutor? Hardware { get; }
}

/// <summary>The guard refused the action (→ <c>ActionsDisabled</c>, <c>ActionDenied</c> or <c>AccessDenied</c>).</summary>
public sealed class ActionRejectedException(GuardVerdict verdict) : Exception(verdict.Message)
{
    public GuardVerdict Verdict { get; } = verdict;
}

/// <summary>Shows the 500-ms action highlight (<c>uix · click</c>, SPEC-PHASE4 §3.8) without blocking or taking input.</summary>
public interface IActionFlash
{
    void Flash(NodeBounds bounds, string label);
}

/// <summary>What executors may use (handed to <see cref="ActionComposition.ExecutorFactory"/>).</summary>
/// <param name="PickerActive">A pick is running (hardware input must not run meanwhile, CLAUDE.md invariant 20).</param>
public sealed record ActionRuntime(ActionPolicy Policy, IActionPlatform Platform, IReadOnlyList<IActionableDriver> Drivers, IDaemonLog Log, Func<bool> PickerActive);

/// <summary>What the composition root hands the action service.</summary>
/// <param name="Drivers">State readers per tech (S19: UIA).</param>
/// <param name="ExecutorFactory">Called once, and only if the policy enables actions.</param>
/// <param name="Clock">Time source of the waiter (tests: a manual clock); <c>null</c> = real time.</param>
/// <param name="Flash">The action highlight; <c>null</c> = none (tests without overlays).</param>
public sealed record ActionComposition(
    ActionPolicy Policy,
    IActionPlatform? Platform = null,
    IReadOnlyList<IActionableDriver>? Drivers = null,
    Func<ActionRuntime, IActionExecutors>? ExecutorFactory = null,
    Func<IActionClock>? Clock = null,
    IActionFlash? Flash = null)
{
    public static ActionComposition ReadOnly { get; } = new(ActionPolicy.Disabled);
}

/// <summary>
/// The action pipeline (ARCHITECTURE §6.5, SPEC-PHASE4 §3–§5): guard, auto-waiting, planning, dry run or dispatch, audit.
/// At most one execution per call, never on an ambiguous target (CLAUDE.md invariants 17/18); typed text never reaches a log,
/// a message or a result (invariant 19).
/// </summary>
public sealed class ActionService : IDisposable
{
    private readonly IElementService _elements;
    private readonly IDaemonLog _log;
    private readonly ActionGuard _guard;
    private readonly IActionPlatform? _platform;
    private readonly Dictionary<string, IActionableDriver> _drivers;
    private readonly IActionExecutors? _executors;
    private readonly Func<IActionClock> _clock;
    private readonly Func<bool> _pickerActive;
    private readonly IActionFlash? _flash;

    public ActionService(ActionComposition composition, IElementService elements, IDaemonLog log, int? daemonProcessId = null, Func<bool>? pickerActive = null)
    {
        ArgumentNullException.ThrowIfNull(composition);
        _elements = elements ?? throw new ArgumentNullException(nameof(elements));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Policy = composition.Policy;
        if (Policy.Enabled && composition.Platform is null)
        {
            throw new ArgumentException("A daemon with actions needs the action platform (client and process checks).", nameof(composition));
        }

        _platform = composition.Platform;
        _guard = new ActionGuard(Policy, _platform, daemonProcessId ?? Environment.ProcessId);
        _drivers = (composition.Drivers ?? []).ToDictionary(d => d.Tech, StringComparer.OrdinalIgnoreCase);
        _clock = composition.Clock ?? (() => new SystemActionClock());
        Audit = new ActionAudit(Policy.Audit, log);

        _pickerActive = pickerActive ?? (() => false);
        _flash = composition.Flash;

        // Default-deny: a read-only daemon has no executors at all (AK-G1).
        _executors = Policy.Enabled
            ? composition.ExecutorFactory?.Invoke(new ActionRuntime(Policy, _platform!, [.. _drivers.Values], log, _pickerActive))
            : null;
    }

    public ActionPolicy Policy { get; }

    /// <summary>Exclusion with the recorder (S27); <c>null</c> = none (tests of actions alone).</summary>
    public Recorder.InputExclusion? Exclusion { get; init; }

    public ActionAudit Audit { get; }

    /// <summary>Executors exist (only with <c>--allow-actions</c>).</summary>
    internal bool HasExecutors => _executors is not null;

    public ActionPolicyInfo PolicyInfo => Policy.ToInfo();

    public void Dispose()
    {
        (_executors as IDisposable)?.Dispose();
        Audit.Dispose();
    }

    /// <exception cref="ActionRejectedException">The guard refused (not for dry runs, which report it in <c>policy</c>).</exception>
    /// <exception cref="ActionNotActionableException">No single actionable target within the timeout.</exception>
    /// <exception cref="ActionFailedException">The dispatch failed.</exception>
    /// <exception cref="SelectorSyntaxException">The selector does not parse.</exception>
    public async Task<ActionResult> RunAsync(ActionCaller caller, ActionCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(call);
        var watch = Stopwatch.StartNew();
        var request = call.Request;
        // Sensitivity as seen by any round (invariant 19): a call that ends before the dispatch still knows the target was secret.
        var sensitivity = new StrongBox<bool>(request.Sensitive);
        Outcome? final = null;
        NodeSummary? target = null;
        ActionPlan? planned = null;
        string? activation = null;
        try
        {
            // 1, 2 and 9 do not depend on the target. A real run stops at once; a dry run reports the first violation.
            var policyVerdict = _guard.CheckEnabled();
            int? clientIntegrity = null;
            if (policyVerdict is null)
            {
                policyVerdict = _guard.CheckClient(caller.ProcessId, out clientIntegrity);
            }

            var chordVerdict = ActionGuard.CheckChords(request.Keys);
            if (!call.DryRun && (policyVerdict ?? chordVerdict) is { } early)
            {
                throw new ActionRejectedException(early);
            }

            // S27 (SPEC-PHASE5 §6.1): no executed action while a recording runs; dry runs stay possible.
            if (!call.DryRun && Exclusion?.IsRecording == true)
            {
                using (Exclusion.EnterAction())
                {
                    // throws PickerBusy while recording
                }
            }

            var (resolve, resolveAll) = Resolver(call);
            var timeout = TimeSpan.FromMilliseconds(call.TimeoutMs ?? Policy.DefaultTimeoutMs);
            var wait = await ActionWaiter.WaitAsync(
                resolve,
                (node, ct) => EvaluateAsync(node, call, policyVerdict is null, clientIntegrity, sensitivity, watch, ct),
                new ActionWaitOptions(timeout, _clock()) { RetryStaleTargets = call.ElementId is null },
                cancellationToken,
                resolveAll).ConfigureAwait(false);

            var evaluated = (Evaluated)wait.Evaluation.Payload!;
            planned = evaluated.Plan;
            sensitivity.Value |= evaluated.State.IsSensitive;
            target = _elements.Register(wait.Node);
            var checks = wait.Checks.Select(ToWire).ToArray();
            var waitedMs = Milliseconds(wait.Waited);
            if (call.DryRun)
            {
                // The order of a real run: 1, 2, 9 before resolving, then 4–8 (SPEC-PHASE4 §3.7: policy = the real run's reason).
                var verdict = policyVerdict ?? chordVerdict ?? evaluated.Verdict;
                final = new Outcome("dryRun", null, verdict?.Reason, waitedMs, verdict?.Reason);
                return new ActionResult
                {
                    Executed = false,
                    DryRun = true,
                    Target = target,
                    Mode = ToWire(planned.Mode),
                    Method = planned.Method,
                    WaitedMs = waitedMs,
                    Checks = checks,
                    Policy = verdict?.Reason,
                    Warnings = planned.MayBlock ? ["TargetMayBlock"] : [],
                };
            }

            using var running = Exclusion?.EnterAction();
            var executor = planned.Mode == CoreActionMode.Hardware ? _executors?.Hardware : _executors?.Semantic(wait.Node.Tech);
            if (executor is null)
            {
                throw new ActionNotActionableException("unsupported",
                    $"Running {(planned.Mode == CoreActionMode.Hardware ? "hardware" : wait.Node.Tech)} actions is not available in this daemon yet; dryRun checks the target.",
                    wait.Waited, 1);
            }

            // Guard step 10 (SPEC-PHASE4 §3.4): no hardware input while a pick runs; the hardware executor checks the rest
            // (locked desktop, foreground, hit test) right before its batches.
            if (planned.Mode == CoreActionMode.Hardware && _pickerActive())
            {
                throw new PickerBusyException("A pick is running; hardware actions are not possible until it ends.");
            }

            if (Policy.Flash && _flash is not null && wait.Node.Bounds is { IsEmpty: false } bounds)
            {
                _flash.Flash(bounds, $"uix \u00b7 {ActionPlanner.Name(request.Kind)}");
            }

            // Exactly one dispatch; no retry and no mode change after it (invariant 17). The executor learns whether the guard treated
            // the target as sensitive: a target that turns sensitive only now is refused there (nothing typed, invariant 19).
            var execution = await executor.ExecuteAsync(wait.Node, request with { Sensitive = sensitivity.Value }, planned, cancellationToken).ConfigureAwait(false);
            activation = execution.Activation;
            var warnings = new List<string>(execution.Warnings ?? []);
            if (execution.Dispatched && !warnings.Contains("TargetBusy"))
            {
                warnings.Add("TargetBusy");
            }

            final = new Outcome(execution.Dispatched ? "dispatched" : "executed", null, null, waitedMs, null);
            return new ActionResult
            {
                Executed = true,
                DryRun = false,
                Target = target,
                Mode = ToWire(planned.Mode),
                Method = planned.Method,
                WaitedMs = waitedMs,
                Checks = checks,
                Verified = sensitivity.Value ? null : execution.Verified,
                Dispatched = execution.Dispatched ? true : null,
                Warnings = warnings,
            };
        }
        catch (ActionRejectedException ex)
        {
            final = new Outcome("denied", ex.Verdict.Code, ex.Verdict.Reason, null, null);
            throw;
        }
        catch (ActionNotActionableException ex)
        {
            final = new Outcome("notActionable", UixErrorCodes.NotActionable, ex.Reason, Milliseconds(ex.Waited), null);
            throw;
        }
        catch (ActionFailedException ex)
        {
            activation ??= ex.Activation;
            final = new Outcome("failed", UixErrorCodes.ActionFailed, ex.Reason, null, null);
            throw;
        }
        catch (PickerBusyException ex)
        {
            final = new Outcome("failed", UixErrorCodes.PickerBusy, ex.Reason, null, null);
            throw;
        }
        catch (OperationCanceledException)
        {
            final = new Outcome("cancelled", null, "cancelled", null, null);
            throw;
        }
        catch (SelectorSyntaxException)
        {
            final = new Outcome("notActionable", UixErrorCodes.SelectorSyntax, "invalidSelector", null, null);
            throw;
        }
        catch (ElementStaleException)
        {
            final = new Outcome("failed", UixErrorCodes.ElementStale, "elementStale", null, null);
            throw;
        }
        catch (ElementAccessDeniedException)
        {
            final = new Outcome("denied", UixErrorCodes.AccessDenied, "accessDenied", null, null);
            throw;
        }
        catch (TimeoutException)
        {
            final = new Outcome("notActionable", UixErrorCodes.Timeout, "timeout", null, null);
            throw;
        }
        catch (Exception ex)
        {
            final = new Outcome("failed", null, ex.GetType().Name, null, null);
            throw;
        }
        finally
        {
            var outcome = final!;
            WriteAudit(caller, call, target, planned, outcome, sensitivity.Value, watch, activation);
            _log.Info($"{call.Method} (client #{caller.SessionId}{(call.DryRun ? ", dry run" : "")}): {outcome.Name}" +
                      $"{(outcome.Reason is { } r ? $" ({r})" : "")}{(planned is { } p ? $" via {p.Method}" : "")}" +
                      $"{(target is { } t ? $" on {t.Role} '{Cut(t.Name)}' in {t.Process ?? "?"}" : "")} after {watch.ElapsedMilliseconds} ms");
        }
    }

    private (Func<CancellationToken, ValueTask<IReadOnlyList<INode>>> Resolve, Func<CancellationToken, ValueTask<IReadOnlyList<INode>>>? All) Resolver(ActionCall call)
    {
        if (call.ElementId is { } id)
        {
            // A stale id fails at once (ids are bound to the element's identity); only selectors wait for an element to appear.
            return (async ct => [await _elements.ResolveNodeAsync(id, ct).ConfigureAwait(false)], null);
        }

        var analysis = SelectorEngine.Analyze(call.Selector!, _elements.Drivers);
        static IReadOnlyList<INode> Complete(MatchResult result)
        {
            // Skipped (hung) parts could hold another match: fewer than two matches prove nothing then (invariant 18).
            if (result.Matches.Count < 2 && result.Diagnostics.FirstOrDefault(d => d.Code == DiagnosticCodes.PartialResult) is { } partial)
            {
                throw new IncompleteResolutionException(partial.Message);
            }

            return result.Matches;
        }

        if (analysis.SyntaxError is { } syntax)
        {
            throw new SelectorSyntaxException(syntax);
        }

        if (!analysis.Ok)
        {
            var errors = string.Join("; ", analysis.Diagnostics.Where(d => d.IsError).Select(d => d.Message));
            throw new ActionNotActionableException("invalidSelector", $"The selector cannot be evaluated: {errors}", TimeSpan.Zero, 0);
        }

        var ast = analysis.Ast!;
        return (
            async ct => Complete(await SelectorMatcher.MatchAsync(ast, _elements.Drivers, new MatchOptions(MatchOptions.DefaultRegexTimeout, StopAfter: 2), ct).ConfigureAwait(false)),
            async ct => (await SelectorMatcher.MatchAsync(ast, _elements.Drivers, new MatchOptions(MatchOptions.DefaultRegexTimeout, StopAfter: 1000), ct).ConfigureAwait(false)).Matches);
    }

    private async ValueTask<TargetEvaluation> EvaluateAsync(
        INode node, ActionCall call, bool guardTarget, int? clientIntegrity, StrongBox<bool> sensitivity, Stopwatch watch, CancellationToken cancellationToken)
    {
        var request = call.Request;
        if (!_drivers.TryGetValue(node.Tech, out var driver))
        {
            throw new ActionNotActionableException("unsupported",
                $"Actions on '{node.Tech}' elements are not available yet (drivers with actions: {string.Join(", ", _drivers.Keys)}).", watch.Elapsed, 1);
        }

        var state = await driver.ReadStateAsync(node, request, cancellationToken).ConfigureAwait(false);
        sensitivity.Value |= state.IsSensitive;

        // 4–8 run again for every resolved target: a selector can match another element while waiting (SPEC-PHASE4 §3.4).
        // 4–6 here, 7 (driver and mode) next, 8 (secrets) last.
        GuardVerdict? verdict = null;
        if (guardTarget)
        {
            verdict = _guard.CheckTarget(node.Tech, request, state, _guard.ResolveProcesses(state), call.Scope, clientIntegrity);
            if (verdict is not null && !call.DryRun)
            {
                throw new ActionRejectedException(verdict);
            }
        }

        // A read-only daemon plans as if both modes were allowed, so a dry run shows what would happen.
        var semanticAllowed = !Policy.Enabled || Policy.AllowSemantic;
        var hardwareAllowed = !Policy.Enabled || Policy.AllowHardware;
        var outcome = ActionPlanner.Plan(request, state, semanticAllowed, hardwareAllowed);
        if (outcome.Failure == PlanFailureReason.ModeNotAllowed)
        {
            var modeVerdict = ActionGuard.ModeNotAllowed(outcome.Message!, null);
            if (!call.DryRun)
            {
                throw new ActionRejectedException(modeVerdict);
            }

            verdict ??= modeVerdict;
            outcome = ActionPlanner.Plan(request, state, true, true);
        }

        if (guardTarget && verdict is null && _guard.CheckSensitive(request, state, _guard.ResolveProcesses(state)) is { } secret)
        {
            if (!call.DryRun)
            {
                throw new ActionRejectedException(secret);
            }

            verdict = secret;
        }

        if (outcome.Plan is not { } plan)
        {
            throw new ActionNotActionableException(
                outcome.Failure == PlanFailureReason.NoSemanticEquivalent ? "noSemanticEquivalent" : "unsupported", outcome.Message!, watch.Elapsed, 1);
        }

        var screen = _platform?.VirtualScreen ?? new NodeBounds(int.MinValue / 2, int.MinValue / 2, int.MaxValue, int.MaxValue);
        return await ActionabilityRules.EvaluateAsync(driver, node, request, state, plan, screen, cancellationToken, new Evaluated(state, plan, verdict))
            .ConfigureAwait(false);
    }

    private void WriteAudit(ActionCaller caller, ActionCall call, NodeSummary? target, ActionPlan? plan, Outcome outcome, bool sensitive, Stopwatch watch, string? activation)
    {
        var request = call.Request;
        string? text = null;
        if (request.Text is { } typed)
        {
            // Invariant 19: only with audit.logText and never for sensitive targets.
            // Only outcomes that evaluated the final target know whether it was sensitive; earlier ends stay redacted.
            text = Policy.Audit.LogText && !sensitive && outcome.Name is "executed" or "dispatched" or "dryRun"
                ? typed
                : ActionAuditEntry.Redacted(typed);
        }

        Audit.Write(new ActionAuditEntry
        {
            Time = DateTimeOffset.Now,
            Client = caller.Name,
            ClientPid = caller.ProcessId,
            Method = call.Method,
            DryRun = call.DryRun,
            Selector = call.Selector,
            ElementId = call.ElementId,
            Target = target is null ? null : new AuditTarget(target.Tech, target.Role, Cut(target.Name), target.Process, target.Pid, target.Rect),
            Mode = request.Mode.ToString().ToLowerInvariant(),
            MethodUsed = plan?.Method,
            Outcome = outcome.Name,
            ErrorCode = outcome.Code,
            Reason = outcome.Reason,
            Policy = outcome.Policy,
            Text = text,
            Sensitive = request.Text is null ? null : sensitive,
            Keys = request.Keys?.ToString(),
            Item = request.ItemText ?? (request.ItemNth is { } nth ? "#" + nth : null),
            WaitedMs = outcome.WaitedMs,
            Activation = activation,
            DurationMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds),
        });
    }

    private static string? Cut(string? name) => name is { Length: > 80 } ? name[..80] : name;

    private static int Milliseconds(TimeSpan span) => (int)Math.Clamp(span.TotalMilliseconds, 0, int.MaxValue);

    internal static WireActionMode ToWire(CoreActionMode mode) => mode switch
    {
        CoreActionMode.Semantic => WireActionMode.Semantic,
        CoreActionMode.Hardware => WireActionMode.Hardware,
        _ => WireActionMode.Auto,
    };

    internal static WireActionCheck ToWire(CoreActionCheck check) => new() { Name = check.Name, Passed = check.Passed, Detail = check.Detail };

    private sealed record Evaluated(ActionTargetState State, ActionPlan Plan, GuardVerdict? Verdict);

    private sealed record Outcome(string Name, int? Code, string? Reason, int? WaitedMs, string? Policy);
}
