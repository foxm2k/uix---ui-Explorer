using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;

namespace Uix.Platform.Windows;

/// <summary>
/// Mandatory integrity levels, used to detect UIPI: a process cannot automate windows of a process with a higher level
/// (e.g. an app started "as administrator").
/// </summary>
public static class ProcessIntegrity
{
    public const int Untrusted = 0x0000;
    public const int Low = 0x1000;
    public const int Medium = 0x2000;
    public const int High = 0x3000;
    public const int System = 0x4000;

    private static readonly Lazy<int> s_current = new(() => TryGetLevel(Environment.ProcessId, out var level) == LevelQuery.Ok ? level : Medium);

    /// <summary>Integrity level (RID) of this process.</summary>
    public static int Current => s_current.Value;

    /// <summary>
    /// True if <paramref name="pid"/> runs at a higher integrity level than this process, or is so protected that its
    /// level cannot even be queried. False for processes at the same or a lower level and for processes that are gone.
    /// </summary>
    public static bool IsHigherThanCurrent(int pid) => TryGetLevel(pid, out var level) switch
    {
        LevelQuery.Ok => level > Current,
        LevelQuery.AccessDenied => true,
        _ => false,
    };

    internal enum LevelQuery
    {
        Ok,
        AccessDenied,
        Failed,
    }

    internal static unsafe LevelQuery TryGetLevel(int pid, out int level)
    {
        level = 0;
        if (pid <= 0)
        {
            return LevelQuery.Failed;
        }

        var process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process.IsNull)
        {
            return Classify(Marshal.GetLastPInvokeError());
        }

        try
        {
            HANDLE token;
            if (!PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, &token))
            {
                return Classify(Marshal.GetLastPInvokeError());
            }

            try
            {
                const int capacity = 256;
                var buffer = stackalloc byte[capacity];
                uint length;
                if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIntegrityLevel, buffer, capacity, &length))
                {
                    return Classify(Marshal.GetLastPInvokeError());
                }

                var label = (TOKEN_MANDATORY_LABEL*)buffer;
                var sid = label->Label.Sid;
                var count = *PInvoke.GetSidSubAuthorityCount(sid);
                if (count == 0)
                {
                    return LevelQuery.Failed;
                }

                level = (int)*PInvoke.GetSidSubAuthority(sid, (uint)(count - 1));
                return LevelQuery.Ok;
            }
            finally
            {
                PInvoke.CloseHandle(token);
            }
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }

    private static LevelQuery Classify(int win32Error) =>
        win32Error == (int)WIN32_ERROR.ERROR_ACCESS_DENIED ? LevelQuery.AccessDenied : LevelQuery.Failed;
}
