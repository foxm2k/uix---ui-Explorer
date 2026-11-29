namespace Uix.Driver.Uia;

/// <summary>UI Automation backend (SPEC §3 Should: <c>--automation uia2</c>).</summary>
public enum UiaAutomationKind
{
    /// <summary>Native UIA via COM (FlaUI.UIA3), the default.</summary>
    Uia3,

    /// <summary>Managed UIA of .NET (System.Windows.Automation via FlaUI.UIA2), an alternative for old providers.</summary>
    Uia2,
}

/// <param name="ConnectionTimeout">UIA connection timeout to target providers (UIA3 only).</param>
/// <param name="TransactionTimeout">UIA transaction timeout for a single call (UIA3 only).</param>
/// <param name="DispatcherTimeout">Watchdog budget for one call on a UIA worker (should exceed both UIA timeouts).</param>
/// <param name="ExcludedProcessIds">Elements of these processes are never returned (e.g. the daemon's own overlays).</param>
/// <param name="Automation">UIA backend.</param>
/// <param name="MaxProcessLanes">Upper bound of per-process worker lanes (ARCHITECTURE §6).</param>
/// <param name="LaneIdleTimeout">An unused process lane is closed after this time; <c>null</c> = 60 s.</param>
/// <param name="MaxStuckWorkersPerLane">Stuck workers per lane before calls to that process fail fast.</param>
public sealed record UiaDriverOptions(
    TimeSpan ConnectionTimeout,
    TimeSpan TransactionTimeout,
    TimeSpan DispatcherTimeout,
    IReadOnlySet<int> ExcludedProcessIds,
    UiaAutomationKind Automation = UiaAutomationKind.Uia3,
    int MaxProcessLanes = 16,
    TimeSpan? LaneIdleTimeout = null,
    int MaxStuckWorkersPerLane = 2)
{
    public static UiaDriverOptions Default { get; } = new(
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(8),
        new HashSet<int> { Environment.ProcessId });
}
