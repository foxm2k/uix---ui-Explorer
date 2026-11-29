using Windows.Win32;

namespace Uix.Platform.Windows;

/// <summary>Ends the current process without running DLL detach handlers.</summary>
public static class ProcessExit
{
    /// <summary>
    /// <c>TerminateProcess</c> on the current process. Use only after every cleanup is done (logs flushed, pipe and
    /// single-instance object released): a native thread that was stopped while holding a lock (e.g. inside UI Automation)
    /// can otherwise make the DLL detach phase of a normal exit spin forever (observed in S8).
    /// </summary>
    public static void TerminateCurrent(int exitCode)
    {
        Console.Out.Flush();
        Console.Error.Flush();
        PInvoke.TerminateProcess(PInvoke.GetCurrentProcess(), unchecked((uint)exitCode));
    }
}
