using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Uix.Platform.Windows;

public static class ProcessImage
{
    /// <summary>
    /// Returns the image file name (e.g. <c>notepad.exe</c>) of a process, or <c>null</c> if it cannot be queried.
    /// Uses PROCESS_QUERY_LIMITED_INFORMATION, which also works for most elevated processes.
    /// </summary>
    public static unsafe string? TryGetImageName(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        var handle = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle.IsNull)
        {
            return null;
        }

        try
        {
            const int capacity = 1024;
            var buffer = stackalloc char[capacity];
            var size = (uint)capacity;
            if (!PInvoke.QueryFullProcessImageName(handle, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, new PWSTR(buffer), &size))
            {
                return null;
            }

            return Path.GetFileName(new string(buffer, 0, (int)size));
        }
        finally
        {
            PInvoke.CloseHandle(handle);
        }
    }
}
