namespace Uix.Driver.Uia.Tests;

/// <summary>
/// The handoff of a UIA event registration from the lane to the caller of <c>UiaDriver.WatchAsync</c> (S24 review): a registration that
/// finishes after the caller gave up (timeout while the target hung) is removed by exactly one side and never leaks.
/// </summary>
public sealed class WatchHandoffTests
{
    [Fact]
    public void A_value_delivered_while_the_caller_waits_goes_to_the_caller()
    {
        var handoff = new WatchHandoff<object>();
        var value = new object();
        Assert.True(handoff.Deliver(value));
    }

    [Fact]
    public void A_value_delivered_after_the_caller_gave_up_stays_with_the_lane()
    {
        var handoff = new WatchHandoff<object>();
        Assert.Null(handoff.Abandon()); // nothing delivered yet: the caller has nothing to clean up
        Assert.False(handoff.Deliver(new object())); // the lane must clean up
    }

    [Fact]
    public void A_caller_that_fails_after_the_delivery_cleans_it_up()
    {
        var handoff = new WatchHandoff<object>();
        var value = new object();
        Assert.True(handoff.Deliver(value));
        Assert.Same(value, handoff.Abandon());
    }

    [Fact]
    public void Exactly_one_side_owns_the_value_under_races()
    {
        for (var i = 0; i < 2000; i++)
        {
            var handoff = new WatchHandoff<object>();
            var value = new object();
            var laneOwns = false;
            object? callerCleans = null;
            Parallel.Invoke(() => laneOwns = !handoff.Deliver(value), () => callerCleans = handoff.Abandon());
            // Either the lane keeps it (caller abandoned first) or the caller cleans it up (delivered first) – never both, never none.
            Assert.True(laneOwns ^ callerCleans is not null, $"round {i}: lane {laneOwns}, caller {callerCleans is not null}");
        }
    }
}
