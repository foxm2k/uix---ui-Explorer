using Windows.Win32;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.Threading;

namespace Uix.Platform.Windows;

/// <summary>Bitness of other processes (S17: 32-bit JVMs are not reachable for the 64-bit Java Access Bridge).</summary>
public static class ProcessArchitecture
{
    /// <summary>
    /// Whether a process runs under WOW64, i.e. is a 32-bit process on 64-bit Windows (<c>IsWow64Process2</c>);
    /// <c>null</c> if it cannot be queried (gone, access denied).
    /// </summary>
    public static unsafe bool? IsWow64(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        using var handle = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (handle.IsInvalid)
        {
            return null;
        }

        if (!PInvoke.IsWow64Process2(handle, out var processMachine, out _))
        {
            return null;
        }

        return processMachine != IMAGE_FILE_MACHINE.IMAGE_FILE_MACHINE_UNKNOWN;
    }
}
