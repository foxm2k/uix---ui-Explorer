using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.Threading;

namespace Uix.Platform.Windows;

/// <param name="ImagePath">Full image path, <c>null</c> if it cannot be queried.</param>
/// <param name="IntegrityLevel">Mandatory integrity level (RID); <c>null</c> = the token could not be read (e.g. protected process).</param>
/// <param name="ParentProcessId">0 = unknown or not asked for.</param>
/// <param name="IsAppContainer"><c>null</c> = the token could not be read.</param>
public sealed record ProcessDetails(int ProcessId, string? ImagePath, int? IntegrityLevel, int ParentProcessId, bool? IsAppContainer)
{
    public string? ImageName => ImagePath is null ? null : Path.GetFileName(ImagePath);
}

/// <summary>
/// Facts about processes for the action guard (SPEC-PHASE4 §3.4/§3.5): image, integrity level, AppContainer, parent, and the
/// client process of a pipe connection. Only <c>PROCESS_QUERY_LIMITED_INFORMATION</c>; never touches the process otherwise.
/// </summary>
public static class ProcessInfo
{
    /// <summary>Details of a running process; <c>null</c> if it is gone or cannot be opened at all.</summary>
    /// <param name="withParent">Look up the parent too (a toolhelp snapshot of all processes; only when needed).</param>
    public static unsafe ProcessDetails? Describe(int pid, bool withParent = false)
    {
        if (pid <= 0)
        {
            return null;
        }

        var process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process.IsNull)
        {
            return null;
        }

        try
        {
            string? path = null;
            const int capacity = 1024;
            var buffer = stackalloc char[capacity];
            var size = (uint)capacity;
            if (PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, new PWSTR(buffer), &size))
            {
                path = new string(buffer, 0, (int)size);
            }

            int? level = ProcessIntegrity.TryGetLevel(pid, out var rid) == ProcessIntegrity.LevelQuery.Ok ? rid : null;
            return new ProcessDetails(pid, path, level, withParent ? ParentOf(pid) : 0, IsAppContainer(process));
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }

    /// <summary>Process at the other end of a named-pipe connection (server side), <c>null</c> if unknown.</summary>
    public static int? PipeClientProcessId(SafePipeHandle pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return PInvoke.GetNamedPipeClientProcessId(pipe, out var pid) && pid != 0 ? (int)pid : null;
    }

    /// <summary>Process at the other end of a named-pipe connection (client side: the server), <c>null</c> if unknown.</summary>
    public static int? PipeServerProcessId(SafePipeHandle pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return PInvoke.GetNamedPipeServerProcessId(pipe, out var pid) && pid != 0 ? (int)pid : null;
    }

    /// <summary>
    /// The process and its ancestors (pid and image name), innermost first, from one toolhelp snapshot; stops at a cycle, at a
    /// missing parent or after <paramref name="maxDepth"/> entries. A parent id may have been reused by a newer process: callers
    /// treat the chain as a hint (S28: the browser above a native host's <c>cmd.exe</c>).
    /// </summary>
    public static IReadOnlyList<(int ProcessId, string ImageName)> AncestorChain(int pid, int maxDepth = 8)
    {
        var all = new Dictionary<int, (int Parent, string Image)>();
        using (var snapshot = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0))
        {
            if (snapshot.IsInvalid)
            {
                return [];
            }

            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (PInvoke.Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    all[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, entry.szExeFile.ToString());
                }
                while (PInvoke.Process32NextW(snapshot, ref entry));
            }
        }

        var chain = new List<(int, string)>();
        var seen = new HashSet<int>();
        for (var current = pid; chain.Count < maxDepth && seen.Add(current) && all.TryGetValue(current, out var info); current = info.Parent)
        {
            chain.Add((current, info.Image));
        }

        return chain;
    }

    private static unsafe bool? IsAppContainer(HANDLE process)
    {
        HANDLE token;
        if (!PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, &token))
        {
            return null;
        }

        try
        {
            uint value = 0;
            uint length;
            return PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenIsAppContainer, &value, sizeof(uint), &length) ? value != 0 : null;
        }
        finally
        {
            PInvoke.CloseHandle(token);
        }
    }

    private static unsafe int ParentOf(int pid)
    {
        using var snapshot = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (snapshot.IsInvalid)
        {
            return 0;
        }

        var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
        if (!PInvoke.Process32FirstW(snapshot, ref entry))
        {
            return 0;
        }

        do
        {
            if (entry.th32ProcessID == (uint)pid)
            {
                return (int)entry.th32ParentProcessID;
            }
        }
        while (PInvoke.Process32NextW(snapshot, ref entry));

        return 0;
    }
}
