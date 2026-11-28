using System.Diagnostics;

namespace Uix.Platform.Windows.Tests;

/// <summary>UIPI detection: which processes run with more privileges than ours (basis of <c>AccessDenied</c>).</summary>
public class ProcessIntegrityTests
{
    [Fact]
    public void Own_process_runs_at_medium_or_high_integrity()
    {
        Assert.Contains(ProcessIntegrity.Current, new[] { ProcessIntegrity.Medium, ProcessIntegrity.High });
        Assert.False(ProcessIntegrity.IsHigherThanCurrent(Environment.ProcessId));
    }

    [Fact]
    public void Protected_system_process_counts_as_higher()
    {
        // csrss runs at System integrity and is protected: even its level cannot be queried.
        using var csrss = Process.GetProcessesByName("csrss").First();
        Assert.True(ProcessIntegrity.IsHigherThanCurrent(csrss.Id));
    }

    [Fact]
    public void Same_user_child_process_is_not_higher()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            Assert.False(ProcessIntegrity.IsHigherThanCurrent(child.Id));
        }
        finally
        {
            child.Kill();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MaxValue - 3)]
    public void Invalid_or_vanished_processes_are_not_higher(int pid) =>
        Assert.False(ProcessIntegrity.IsHigherThanCurrent(pid));
}
