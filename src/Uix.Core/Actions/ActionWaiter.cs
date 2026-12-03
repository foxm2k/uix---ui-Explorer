using System.Diagnostics;
using Uix.Core.Drivers;

namespace Uix.Core.Actions;

/// <summary>Time source of the waiter; tests use a manual clock (SPEC-PHASE4 §14).</summary>
public interface IActionClock
{
    /// <summary>Monotonic time since an arbitrary start.</summary>
    TimeSpan Elapsed { get; }

    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>Real time (<see cref="Stopwatch"/> and <see cref="Task.Delay(TimeSpan, CancellationToken)"/>).</summary>
public sealed class SystemActionClock : IActionClock
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();

    public TimeSpan Elapsed => _watch.Elapsed;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

/// <summary>
/// One round's evaluation of the single resolved target: its checks in report order and, for hardware paths, the rectangle the
/// stability check compares. A policy denial or a missing plan is not "wait more": the evaluator throws, and the waiter lets the
/// exception through.
/// </summary>
/// <param name="Payload">Whatever the caller needs back on success (state, plan).</param>
public sealed record TargetEvaluation(IReadOnlyList<ActionCheck> Checks, bool RequiresStable, NodeBounds? Bounds, object? Payload = null)
{
    public bool Passed => Checks.All(c => c.Passed);
}

/// <param name="Timeout"><see cref="TimeSpan.Zero"/> = exactly one round (plus one stability sample for hardware paths).</param>
public sealed record ActionWaitOptions(TimeSpan Timeout, IActionClock Clock)
{
    /// <summary>Several matches for this long without a break end the wait with <c>ambiguous</c> (SPEC-PHASE4 §4.3).</summary>
    public TimeSpan AmbiguityGrace { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Two equal rectangles at least this far apart make an element stable.</summary>
    public TimeSpan StableInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>Poll intervals; the last one repeats.</summary>
    public IReadOnlyList<TimeSpan> Intervals { get; init; } = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(250)];

    /// <summary>
    /// A round whose budget was at least this long and still ran out means a hung target (→ <see cref="TimeoutException"/>), not
    /// the last check's reason; a shorter remainder at the end of the wait keeps the last reason.
    /// </summary>
    public TimeSpan HangThreshold { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Budget of the extra resolution that counts all matches for an ambiguity error.</summary>
    public TimeSpan CountBudget { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Selectors: a match that disappears between resolving and evaluating is "not found" for this round and the wait goes on
    /// (SPEC-PHASE4 §6.1). Element ids: <c>false</c>, the stale error ends the wait at once.
    /// </summary>
    public bool RetryStaleTargets { get; init; }
}

/// <param name="Waited">Time from the start of the wait until the target was ready.</param>
public sealed record WaitResult(INode Node, TargetEvaluation Evaluation, TimeSpan Waited, IReadOnlyList<ActionCheck> Checks);

/// <summary>
/// The target did not become actionable (→ <c>NotActionable</c>, -32011). Never carries typed text.
/// </summary>
/// <param name="reason"><c>notFound</c>, <c>ambiguous</c>, <c>notVisible</c>, <c>notEnabled</c>, <c>notEditable</c>, <c>notStable</c>,
/// <c>occluded</c>, <c>unsupported</c>, <c>noSemanticEquivalent</c>, <c>invalidSelector</c>.</param>
public sealed class ActionNotActionableException(
    string reason, string message, TimeSpan waited, int? count = null, IReadOnlyList<string>? unmet = null, IReadOnlyList<INode>? matches = null,
    IReadOnlyList<ActionCheck>? checks = null) : Exception(message)
{
    public string Reason { get; } = reason;

    public TimeSpan Waited { get; } = waited;

    public int? Count { get; } = count;

    public IReadOnlyList<string> Unmet { get; } = unmet ?? [];

    /// <summary><c>ambiguous</c>: the first matches.</summary>
    public IReadOnlyList<INode> Matches { get; } = matches ?? [];

    /// <summary>The checks of the last round that saw a single target.</summary>
    public IReadOnlyList<ActionCheck> Checks { get; } = checks ?? [];
}

/// <summary>
/// The resolution of this round is incomplete (parts of the tree did not answer), so a single match does not prove uniqueness
/// (invariant 18). The waiter keeps polling; if the wait ends that way, it is a <see cref="TimeoutException"/>.
/// </summary>
public sealed class IncompleteResolutionException(string message) : Exception(message);

/// <summary>
/// Auto-waiting (SPEC-PHASE4 §4): polls until exactly one target passes all checks, then returns it. Waits only before the
/// dispatch (CLAUDE.md invariant 17). Driver-neutral: the caller supplies how to resolve the target and how to evaluate it.
/// </summary>
public static class ActionWaiter
{
    /// <summary>How many matches an ambiguity error lists.</summary>
    public const int MaxReportedMatches = 5;

    /// <param name="resolve">Matches of the target in this round (selectors: up to two suffice; an element id: one or a stale error).</param>
    /// <param name="evaluate">Checks of the single match.</param>
    /// <param name="resolveAll">For the ambiguity error: all matches (count and the first ones); <c>null</c> = reuse the round's matches.</param>
    /// <exception cref="ActionNotActionableException">The wait ended without an actionable target.</exception>
    /// <exception cref="TimeoutException">The target did not answer within the timeout before any round completed (a hung application).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired (request cancelled, client gone).</exception>
    public static async Task<WaitResult> WaitAsync(
        Func<CancellationToken, ValueTask<IReadOnlyList<INode>>> resolve,
        Func<INode, CancellationToken, ValueTask<TargetEvaluation>> evaluate,
        ActionWaitOptions options,
        CancellationToken cancellationToken,
        Func<CancellationToken, ValueTask<IReadOnlyList<INode>>>? resolveAll = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(evaluate);
        ArgumentNullException.ThrowIfNull(options);
        var clock = options.Clock;
        var start = clock.Elapsed;
        var singleRound = options.Timeout <= TimeSpan.Zero;
        var deadline = start + options.Timeout;
        TimeSpan? ambiguousSince = null;
        (string Identity, NodeBounds? Bounds, TimeSpan Since)? stableSample = null;
        Failure? last = null;
        var rounds = 0;
        var stabilitySampleTaken = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await RoundAsync().ConfigureAwait(false);
            if (outcome.Result is { } done)
            {
                return done;
            }

            last = outcome.Failure ?? last;
            var now = clock.Elapsed;
            if (last is { Reason: "ambiguous" } && ambiguousSince is { } since && now - since >= options.AmbiguityGrace)
            {
                throw await AmbiguousAsync(last).ConfigureAwait(false);
            }

            TimeSpan delay;
            if (outcome.StabilityPending && (!singleRound || !stabilitySampleTaken))
            {
                // Hardware paths need two equal rectangles: sample again soon, also in a single-round check (timeoutMs: 0).
                stabilitySampleTaken = true;
                delay = options.StableInterval;
                if (!singleRound && now + delay > deadline)
                {
                    throw End(last!, now);
                }
            }
            else if (singleRound || now >= deadline)
            {
                if (last is { Reason: "ambiguous" })
                {
                    throw await AmbiguousAsync(last).ConfigureAwait(false);
                }

                throw End(last!, now);
            }
            else
            {
                var interval = options.Intervals[Math.Min(rounds, options.Intervals.Count - 1)];
                delay = interval < deadline - now ? interval : deadline - now;
            }

            rounds++;
            await clock.DelayAsync(delay, cancellationToken).ConfigureAwait(false);
        }

        async Task<(WaitResult? Result, Failure? Failure, bool StabilityPending)> RoundAsync()
        {
            // Every driver call of a round gets at most the remaining time (SPEC-PHASE4 §4.3); a round that cannot finish in time
            // ends the wait with the last known reason, or – if none ever completed – as a timeout of the target.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var roundBudget = TimeSpan.MaxValue;
            if (!singleRound)
            {
                var remaining = deadline - clock.Elapsed;
                roundBudget = remaining > TimeSpan.FromMilliseconds(1) ? remaining : TimeSpan.FromMilliseconds(1);
                budget.CancelAfter(roundBudget);
            }

            try
            {
                IReadOnlyList<INode> matches;
                try
                {
                    matches = await resolve(budget.Token).ConfigureAwait(false);
                }
                catch (IncompleteResolutionException ex)
                {
                    ambiguousSince = null;
                    stableSample = null;
                    return (null, new Failure("notFound", ex.Message, null, [ActionCheckNames.Unique], [], [], Incomplete: true), false);
                }

                if (matches.Count == 0)
                {
                    ambiguousSince = null;
                    stableSample = null;
                    return (null, new Failure("notFound", "No element matches the target.", 0, [ActionCheckNames.Unique], [], matches), false);
                }

                if (matches.Count > 1)
                {
                    ambiguousSince ??= clock.Elapsed;
                    stableSample = null;
                    return (null, new Failure("ambiguous", "The target matches more than one element.", matches.Count, [ActionCheckNames.Unique], [], matches), false);
                }

                ambiguousSince = null;
                var node = matches[0];
                TargetEvaluation evaluation;
                try
                {
                    evaluation = await evaluate(node, budget.Token).ConfigureAwait(false);
                }
                catch (ElementStaleException) when (options.RetryStaleTargets)
                {
                    stableSample = null;
                    return (null, new Failure("notFound", "The matching element disappeared.", 0, [ActionCheckNames.Unique], [], []), false);
                }

                var checks = new List<ActionCheck>(evaluation.Checks.Count + 2) { new(ActionCheckNames.Unique, true) };
                checks.AddRange(evaluation.Checks);
                var failed = evaluation.Checks.FirstOrDefault(c => !c.Passed);
                if (failed is not null)
                {
                    stableSample = null;
                    var unmet = evaluation.Checks.Where(c => !c.Passed).Select(c => c.Name).ToArray();
                    return (null, new Failure(ActionabilityRules.ReasonFor(failed.Name), Message(failed), 1, unmet, checks, matches), false);
                }

                if (!evaluation.RequiresStable)
                {
                    return (new WaitResult(node, evaluation, clock.Elapsed - start, checks), null, false);
                }

                var now = clock.Elapsed;
                if (stableSample is { } sample && sample.Identity == node.Identity && sample.Bounds == evaluation.Bounds)
                {
                    if (now - sample.Since >= options.StableInterval)
                    {
                        checks.Add(new ActionCheck(ActionCheckNames.Stable, true));
                        return (new WaitResult(node, evaluation, now - start, checks), null, false);
                    }
                }
                else
                {
                    stableSample = (node.Identity, evaluation.Bounds, now);
                }

                checks.Add(new ActionCheck(ActionCheckNames.Stable, false, "the element is still moving"));
                return (null, new Failure("notStable", "The element did not stop moving.", 1, [ActionCheckNames.Stable], checks, matches), true);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
            {
                // A hung target is a Timeout (SPEC-PHASE4 §4.3), also after earlier rounds; only a short remainder at the very end of the
                // wait keeps the last reason.
                if (last is null || roundBudget >= options.HangThreshold)
                {
                    throw new TimeoutException(
                        $"The target did not answer within {roundBudget.TotalMilliseconds:0} ms (timeoutMs {options.Timeout.TotalMilliseconds:0}). The application may be hung." +
                        (last is null ? "" : $" Last check: {last.Message}"));
                }

                throw End(last, clock.Elapsed);
            }
        }

        Exception End(Failure failure, TimeSpan now) => failure.Incomplete
            ? new TimeoutException($"{failure.Message} The target cannot be proven unique; waited {(now - start).TotalMilliseconds:0} ms.")
            : Fail(failure, now);

        ActionNotActionableException Fail(Failure failure, TimeSpan now) => new(
            failure.Reason,
            $"{failure.Message} Waited {(now - start).TotalMilliseconds:0} ms.",
            now - start, failure.Count, failure.Unmet, failure.Reason == "ambiguous" ? failure.Matches.Take(MaxReportedMatches).ToArray() : [], failure.Checks);

        async Task<ActionNotActionableException> AmbiguousAsync(Failure failure)
        {
            var all = failure.Matches;
            if (resolveAll is not null)
            {
                using var countBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                countBudget.CancelAfter(options.CountBudget);
                try
                {
                    all = await resolveAll(countBudget.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException or ElementStaleException ||
                                           (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    // The count of the round is good enough.
                }
            }

            var count = Math.Max(all.Count, failure.Count ?? 0);
            var now = clock.Elapsed;
            return new ActionNotActionableException(
                "ambiguous",
                $"The target matches {count} elements; an action needs exactly one. Make the selector more specific (e.g. add aid, name or :nth(1)). Waited {(now - start).TotalMilliseconds:0} ms.",
                now - start, count, [ActionCheckNames.Unique], all.Take(MaxReportedMatches).ToArray());
        }

        static string Message(ActionCheck failed) => failed.Name switch
        {
            ActionCheckNames.Visible => $"The element is not visible ({failed.Detail}).",
            ActionCheckNames.Enabled => "The element is disabled.",
            ActionCheckNames.Editable => "The element does not accept text input.",
            ActionCheckNames.ReceivesEvents => "The element is covered at the click point.",
            ActionCheckNames.Supported => $"The action is not supported on this element ({failed.Detail}).",
            _ => $"Check '{failed.Name}' failed.",
        };
    }

    private sealed record Failure(
        string Reason, string Message, int? Count, IReadOnlyList<string> Unmet, IReadOnlyList<ActionCheck> Checks, IReadOnlyList<INode> Matches,
        bool Incomplete = false);
}
