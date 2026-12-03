using System.IO.Pipes;
using Uix.Core.Drivers;
using Uix.Daemon.Actions;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Capture;

namespace Uix.Daemon.Windows;

/// <summary>Real facts for the action guard: Win32 process and window queries only, never UIA, never a call into a target.</summary>
public sealed class WindowsActionPlatform : IActionPlatform
{
    public int DaemonIntegrity => ProcessIntegrity.Current;

    public NodeBounds VirtualScreen
    {
        get
        {
            var screen = ScreenCapture.VirtualScreen;
            return new NodeBounds(screen.X, screen.Y, screen.Width, screen.Height);
        }
    }

    public ProcessFacts? DescribeProcess(int processId)
    {
        if (ProcessInfo.Describe(processId) is not { } details)
        {
            return null;
        }

        // The parent costs a snapshot of all processes; only WebView2 processes need it (Inspector detection, SPEC-PHASE4 §3.5).
        var parent = string.Equals(details.ImageName, ProtectedProcesses.WebViewHost, StringComparison.OrdinalIgnoreCase)
            ? ProcessInfo.Describe(processId, withParent: true)?.ParentProcessId ?? 0
            : 0;
        return new ProcessFacts(details.ProcessId, details.ImageName, details.ImagePath, details.IntegrityLevel, parent, details.IsAppContainer);
    }

    public int? ClientProcessId(Stream connection) =>
        connection is NamedPipeServerStream { IsConnected: true } pipe ? ProcessInfo.PipeClientProcessId(pipe.SafePipeHandle) : null;

    public int ProcessOfWindow(long windowHandle) => WindowProbe.ProcessIdOf((nint)windowHandle);
}
