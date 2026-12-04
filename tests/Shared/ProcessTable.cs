using System.Diagnostics;
using System.Globalization;

namespace Uix.Tests.Shared;

/// <summary>Running processes of one image with parent and command line (Win32_Process over PowerShell; tests only).</summary>
internal static class ProcessTable
{
    internal sealed record Entry(int ProcessId, int ParentProcessId, string CommandLine);

    public static IReadOnlyList<Entry> Query(string imageName)
    {
        var script = $"Get-CimInstance Win32_Process -Filter \"Name='{imageName}'\" | ForEach-Object {{ \"$($_.ProcessId)`t$($_.ParentProcessId)`t$($_.CommandLine)\" }}";
        var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            throw new TimeoutException("Get-CimInstance Win32_Process did not answer within 30 s");
        }

        return output.Result.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 3))
            .Where(parts => parts.Length == 3)
            .Select(parts => new Entry(
                int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), parts[2]))
            .ToArray();
    }
}
