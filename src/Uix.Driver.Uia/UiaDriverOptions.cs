namespace Uix.Driver.Uia;

/// <param name="ConnectionTimeout">UIA connection timeout to target providers.</param>
/// <param name="TransactionTimeout">UIA transaction timeout for a single call.</param>
/// <param name="DispatcherTimeout">Watchdog budget for one call on the UIA worker (should exceed both UIA timeouts).</param>
/// <param name="ExcludedProcessIds">Elements of these processes are never returned (e.g. the daemon's own overlays).</param>
public sealed record UiaDriverOptions(
    TimeSpan ConnectionTimeout,
    TimeSpan TransactionTimeout,
    TimeSpan DispatcherTimeout,
    IReadOnlySet<int> ExcludedProcessIds)
{
    public static UiaDriverOptions Default { get; } = new(
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(8),
        new HashSet<int> { Environment.ProcessId });
}
