using System.Diagnostics;
using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Core.Tests.Actions;

/// <summary>
/// Auto-waiting (SPEC-PHASE4 §4, AK-W1 against fakes): a scripted world on a manual clock, so "enabled after 300 ms" is exact and
/// the tests take no real time.
/// </summary>
public class ActionWaiterTests
{
    private static readonly NodeBounds Screen = new(0, 0, 1920, 1080);
    private readonly FakeNode _desktop;
    private readonly FakeNode _window;
    private readonly FakeNode _save;
    private readonly DriverRegistry _drivers;
    private readonly FakeActionDriver _actions = new();
    private readonly ManualActionClock _clock = new();

    public ActionWaiterTests()
    {
        _save = new FakeNode("button", ("aid", "save"), ("name", "Save")).At(100, 100, 80, 24);
        _window = new FakeNode("window", ("name", "App"), ("aid", "Main")).At(0, 0, 800, 600).Add(_save);
        _desktop = new FakeNode("pane", ("name", "Desktop")).Add(_window);
        _drivers = new DriverRegistry([new FakeDriver(_desktop)], "uia");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<WaitResult> WaitAsync(
        string selector, ActionRequest request, int timeoutMs = 5000, CancellationToken? ct = null, IActionClock? clock = null,
        Func<ActionWaitOptions, ActionWaitOptions>? configure = null)
    {
        var analysis = SelectorEngine.Analyze(selector, _drivers);
        Assert.True(analysis.Ok);
        return ActionWaiter.WaitAsync(
            async token => (await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, new MatchOptions(MatchOptions.DefaultRegexTimeout, StopAfter: 2), token)).Matches,
            async (node, token) =>
            {
                var state = await _actions.ReadStateAsync(node, request, token);
                var plan = ActionPlanner.Plan(request, state, true, true).Plan ?? throw new InvalidOperationException("no plan");
                return await ActionabilityRules.EvaluateAsync(_actions, node, request, state, plan, Screen, token, plan);
            },
            (configure ?? (o => o))(new ActionWaitOptions(TimeSpan.FromMilliseconds(timeoutMs), clock ?? _clock)),
            ct ?? Ct,
            async token => (await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, null, token)).Matches);
    }

    private static readonly ActionRequest Click = new() { Kind = ActionKind.Click };
    private static readonly ActionRequest HardwareClick = new() { Kind = ActionKind.Click, Mode = ActionMode.Hardware };

    private async Task<ActionNotActionableException> FailsAsync(string selector, ActionRequest request, int timeoutMs = 5000) =>
        await Assert.ThrowsAsync<ActionNotActionableException>(() => WaitAsync(selector, request, timeoutMs));

    [Fact]
    public async Task A_ready_target_is_returned_without_waiting()
    {
        var result = await WaitAsync("window >> button[aid=\"save\"]", Click);
        Assert.Same(_save, result.Node);
        Assert.Equal(TimeSpan.Zero, result.Waited);
        Assert.Empty(_clock.Delays);
        Assert.Equal(["unique", "supported", "visible", "enabled"], result.Checks.Select(c => c.Name));
        Assert.All(result.Checks, c => Assert.True(c.Passed));
        Assert.Equal(new ActionPlan(ActionMode.Semantic, "fake.invoke"), result.Evaluation.Payload);
    }

    [Fact]
    public async Task A_target_that_is_enabled_later_is_used_only_afterwards()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        _clock.OnAdvance = now => _actions.State(_save).Enabled = now >= TimeSpan.FromMilliseconds(300);
        var result = await WaitAsync("window >> button", Click);
        Assert.Equal(TimeSpan.FromMilliseconds(400), result.Waited); // polls at 0, 50, 150, 400
        Assert.Equal([50, 100, 250], _clock.Delays.Select(d => (int)d.TotalMilliseconds));
    }

    [Fact]
    public async Task An_appearing_element_is_awaited()
    {
        var late = new FakeNode("button", ("aid", "late"), ("name", "Late")).At(10, 10, 50, 20);
        _clock.OnAdvance = now =>
        {
            if (now >= TimeSpan.FromMilliseconds(600) && late.Parent is null)
            {
                _window.Add(late);
            }
        };
        var result = await WaitAsync("window >> button[aid=\"late\"]", Click);
        Assert.Same(late, result.Node);
        Assert.Equal(TimeSpan.FromMilliseconds(650), result.Waited); // 0, 50, 150, 400, 650
    }

    [Fact]
    public async Task A_moving_element_waits_for_stability_on_hardware_paths()
    {
        var x = 100;
        _clock.OnAdvance = now =>
        {
            if (now < TimeSpan.FromMilliseconds(300))
            {
                _save.At(x += 10, 100, 80, 24);
            }
        };
        var result = await WaitAsync("window >> button", HardwareClick);
        Assert.Equal(new ActionPlan(ActionMode.Hardware, "sendInput.click"), result.Evaluation.Payload);
        Assert.Contains(result.Checks, c => c is { Name: "stable", Passed: true });
        Assert.Contains(result.Checks, c => c is { Name: "receivesEvents", Passed: true });
        Assert.Equal(TimeSpan.FromMilliseconds(300), result.Waited); // last move at 250, same rectangle 50 ms later

        // Semantic paths do not wait for stability.
        _clock.OnAdvance = _ => _save.At(x += 10, 100, 80, 24);
        Assert.DoesNotContain((await WaitAsync("window >> button", Click)).Checks, c => c.Name == "stable");
    }

    [Fact]
    public async Task An_element_that_never_stops_moving_is_not_stable()
    {
        var x = 100;
        _clock.OnAdvance = _ => _save.At(x += 5, 100, 80, 24);
        var error = await FailsAsync("window >> button", HardwareClick, timeoutMs: 1000);
        Assert.Equal("notStable", error.Reason);
        Assert.Equal(["stable"], error.Unmet);
    }

    [Fact]
    public async Task Two_matches_end_the_wait_as_ambiguous_after_the_grace_period()
    {
        _window.Add(new FakeNode("button", ("aid", "other"), ("name", "Other")).At(200, 100, 80, 24));
        var error = await FailsAsync("window >> button", Click);
        Assert.Equal("ambiguous", error.Reason);
        Assert.Equal(2, error.Count);
        Assert.Equal(2, error.Matches.Count);
        Assert.InRange(error.Waited.TotalMilliseconds, 500, 650); // not the 5 s timeout
        Assert.Equal(0, _actions.ReadCount); // never evaluated, never executed
    }

    [Fact]
    public async Task A_short_duplicate_is_awaited()
    {
        var old = new FakeNode("button", ("aid", "save"), ("name", "Save")).At(300, 100, 80, 24);
        _window.Add(old);
        _clock.OnAdvance = now =>
        {
            if (now >= TimeSpan.FromMilliseconds(200) && old.Parent is not null)
            {
                _window.Remove(old); // the animation ends: the old copy goes away
            }
        };
        var result = await WaitAsync("window >> button[aid=\"save\"]", Click);
        Assert.Same(_save, result.Node);
    }

    [Fact]
    public async Task Ambiguity_reports_the_full_count_and_the_first_five()
    {
        for (var i = 0; i < 6; i++)
        {
            _window.Add(new FakeNode("button", ("aid", $"b{i}")).At(10 * i, 0, 5, 5));
        }

        var error = await FailsAsync("window >> button", Click);
        Assert.Equal(7, error.Count);
        Assert.Equal(5, error.Matches.Count);
    }

    [Fact]
    public async Task Occlusion_fails_with_occluded()
    {
        _actions.Configure(_save, s => s.Occluded = true);
        var error = await FailsAsync("window >> button", HardwareClick, timeoutMs: 1000);
        Assert.Equal("occluded", error.Reason);
        Assert.Equal(["receivesEvents"], error.Unmet);
        Assert.Contains(error.Checks, c => c is { Name: "receivesEvents", Passed: false });
        Assert.Equal(TimeSpan.FromMilliseconds(1000), error.Waited);
    }

    [Fact]
    public async Task Missing_targets_fail_after_the_timeout()
    {
        var error = await FailsAsync("window >> button[aid=\"nope\"]", Click, timeoutMs: 1000);
        Assert.Equal(("notFound", 0), (error.Reason, error.Count));
        Assert.Equal(TimeSpan.FromMilliseconds(1000), error.Waited);
        Assert.Equal([50, 100, 250, 250, 250, 100], _clock.Delays.Select(d => (int)d.TotalMilliseconds)); // the last one is cut to the deadline
    }

    [Fact]
    public async Task Timeout_zero_checks_exactly_once()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        var error = await FailsAsync("window >> button", Click, timeoutMs: 0);
        Assert.Equal("notEnabled", error.Reason);
        Assert.Equal(1, _actions.ReadCount);
        Assert.Empty(_clock.Delays);

        _actions.State(_save).Enabled = true;
        Assert.Same(_save, (await WaitAsync("window >> button", Click, timeoutMs: 0)).Node);

        // Hardware paths take one extra stability sample (50 ms) in the single round.
        var before = _actions.ReadCount;
        var result = await WaitAsync("window >> button", HardwareClick, timeoutMs: 0);
        Assert.Contains(result.Checks, c => c is { Name: "stable", Passed: true });
        Assert.Equal(2, _actions.ReadCount - before);
        Assert.Equal(TimeSpan.FromMilliseconds(50), _clock.Delays.Single());
    }

    [Fact]
    public async Task Disabled_and_read_only_targets_report_the_first_failing_check()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        var error = await FailsAsync("window >> button", Click, timeoutMs: 300);
        Assert.Equal(("notEnabled", "enabled"), (error.Reason, error.Unmet.Single()));

        var field = new FakeNode("edit", ("aid", "field")).At(10, 300, 100, 20);
        _window.Add(field);
        _actions.Configure(field, s => s.Editable = false);
        var type = new ActionRequest { Kind = ActionKind.Type, Text = "x", Mode = ActionMode.Hardware };
        error = await FailsAsync("window >> edit", type, timeoutMs: 300);
        Assert.Equal("notEditable", error.Reason);
    }

    [Fact]
    public async Task Cancellation_returns_quickly_and_nothing_is_evaluated_afterwards()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitAsync("window >> button", Click, timeoutMs: 10000, ct: cts.Token, clock: new SystemActionClock()));
        var reads = _actions.ReadCount;
        Assert.True(watch.ElapsedMilliseconds < 150 + 100, $"{watch.ElapsedMilliseconds} ms");
        await Task.Delay(300, Ct);
        Assert.Equal(reads, _actions.ReadCount);
    }

    [Fact]
    public async Task A_hung_target_is_a_timeout_not_a_not_actionable()
    {
        _actions.BeforeRead = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        await Assert.ThrowsAsync<TimeoutException>(() => WaitAsync("window >> button", Click, timeoutMs: 200));
    }

    [Fact]
    public async Task A_target_that_hangs_after_an_earlier_round_is_still_a_timeout()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        var reads = 0;
        _actions.BeforeRead = (_, ct) => Interlocked.Increment(ref reads) > 1 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;

        // Real clock: the second round must start with a remainder well above the hang threshold, or the rule under test ("a short
        // remainder at the end keeps the last reason", next test) applies instead. With 600 ms a first round slowed by the parallel
        // test run left less than 300 ms (S31 hardening); 2 s leave room for any such delay.
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => WaitAsync(
            "window >> button", Click, timeoutMs: 2000, clock: new SystemActionClock(), configure: o => o with { HangThreshold = TimeSpan.FromMilliseconds(300) }));
        Assert.Contains("disabled", ex.Message);
    }

    [Fact]
    public async Task A_short_remainder_at_the_end_keeps_the_last_reason()
    {
        _actions.Configure(_save, s => s.Enabled = false);
        var reads = 0;
        _actions.BeforeRead = (_, ct) => Interlocked.Increment(ref reads) > 1 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(() => WaitAsync("window >> button", Click, timeoutMs: 300, clock: new SystemActionClock()));
        Assert.Equal("notEnabled", ex.Reason);
    }

    [Fact]
    public async Task A_selector_target_that_goes_stale_is_resolved_again()
    {
        _actions.Configure(_save, s => s.Failure = new ElementStaleException("gone"));
        _clock.OnAdvance = now => _actions.State(_save).Failure = now >= TimeSpan.FromMilliseconds(100) ? null : _actions.State(_save).Failure;
        var result = await WaitAsync("window >> button", Click, configure: o => o with { RetryStaleTargets = true });
        Assert.Same(_save, result.Node);
        Assert.Equal(TimeSpan.FromMilliseconds(150), result.Waited);

        _actions.State(_save).Failure = new ElementStaleException("gone");
        _clock.OnAdvance = null;
        var notFound = await Assert.ThrowsAsync<ActionNotActionableException>(() => WaitAsync("window >> button", Click, timeoutMs: 200, configure: o => o with { RetryStaleTargets = true }));
        Assert.Equal("notFound", notFound.Reason);
    }

    [Fact]
    public async Task Counting_all_matches_for_an_ambiguity_error_has_its_own_budget()
    {
        _window.Add(new FakeNode("button", ("aid", "other"), ("name", "Other")).At(200, 100, 80, 24));
        var watch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<ActionNotActionableException>(() => ActionWaiter.WaitAsync(
            _ => ValueTask.FromResult<IReadOnlyList<INode>>([_save, _save]),
            (_, _) => throw new InvalidOperationException("not evaluated"),
            new ActionWaitOptions(TimeSpan.Zero, new SystemActionClock()) { CountBudget = TimeSpan.FromMilliseconds(100) },
            Ct,
            async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return [];
            }));
        Assert.Equal("ambiguous", ex.Reason);
        Assert.Equal(2, ex.Count);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task An_incomplete_resolution_is_never_unique()
    {
        var rounds = 0;
        ValueTask<IReadOnlyList<INode>> Resolve(CancellationToken _) =>
            Interlocked.Increment(ref rounds) <= 2 ? throw new IncompleteResolutionException("1 part(s) of the tree did not respond.") : ValueTask.FromResult<IReadOnlyList<INode>>([_save]);
        async ValueTask<TargetEvaluation> Evaluate(INode node, CancellationToken ct)
        {
            var state = await _actions.ReadStateAsync(node, Click, ct);
            var plan = ActionPlanner.Plan(Click, state, true, true).Plan!;
            return await ActionabilityRules.EvaluateAsync(_actions, node, Click, state, plan, Screen, ct, plan);
        }

        var result = await ActionWaiter.WaitAsync(Resolve, Evaluate, new ActionWaitOptions(TimeSpan.FromSeconds(5), _clock), Ct);
        Assert.Same(_save, result.Node);
        Assert.Equal(TimeSpan.FromMilliseconds(150), result.Waited);

        rounds = int.MinValue; // never completes
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => ActionWaiter.WaitAsync(Resolve, Evaluate, new ActionWaitOptions(TimeSpan.FromMilliseconds(300), _clock), Ct));
        Assert.Contains("unique", ex.Message);
    }

    [Fact]
    public async Task Driver_errors_pass_through()
    {
        _actions.Configure(_save, s => s.Failure = new ElementStaleException("gone"));
        await Assert.ThrowsAsync<ElementStaleException>(() => WaitAsync("window >> button", Click));
    }
}
