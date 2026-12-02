using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Uix.Driver.Java.Jab;

/// <summary>
/// Locates <c>WindowsAccessBridge-64.dll</c> (never shipped with Uix, SPEC-PHASE3 §8): <c>System32</c> first (installed by Java 8+
/// runtimes and by <c>jabswitch</c>'s setup), then the <c>bin</c> folders of <c>JAVA_HOME</c> and of the JDKs/JREs registered under
/// <c>HKLM\SOFTWARE\JavaSoft</c> (read only). Loading is a separate step (<see cref="Load"/>), done on first use.
/// </summary>
public sealed class NativeJabProvider(IReadOnlyList<string>? candidates = null) : IJabProvider
{
    public const string DllName = "WindowsAccessBridge-64.dll";

    private static readonly string[] s_registryRoots =
        [@"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE", @"SOFTWARE\JavaSoft\Java Development Kit", @"SOFTWARE\JavaSoft\Java Runtime Environment"];

    /// <summary>Candidate paths in search order (explicit list, or <see cref="DefaultCandidates"/>).</summary>
    public IReadOnlyList<string> Candidates => candidates ?? DefaultCandidates();

    public string? Locate() => Candidates.FirstOrDefault(File.Exists);

    public IJabApi Load(string path) => NativeJabApi.Load(path);

    public static IReadOnlyList<string> DefaultCandidates()
    {
        var result = new List<string> { Path.Combine(Environment.SystemDirectory, DllName) };
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome)
        {
            result.Add(Path.Combine(javaHome, "bin", DllName));
        }

        foreach (var home in RegisteredJavaHomes())
        {
            result.Add(Path.Combine(home, "bin", DllName));
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> RegisteredJavaHomes()
    {
        var homes = new List<string>();
        foreach (var root in s_registryRoots)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(root);
                if (key is null)
                {
                    continue;
                }

                foreach (var version in key.GetSubKeyNames().OrderDescending(StringComparer.OrdinalIgnoreCase))
                {
                    using var sub = key.OpenSubKey(version);
                    if (sub?.GetValue("JavaHome") is string { Length: > 0 } home)
                    {
                        homes.Add(home);
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // not readable: skip
            }
        }

        return homes;
    }
}

/// <summary>
/// The real bridge: <c>WindowsAccessBridge-64.dll</c> through <see cref="NativeLibrary"/> and unmanaged function pointers with
/// blittable structs (64-bit layout: <c>vmID</c> is a 32-bit <c>long</c>, <c>JOBJECT64</c> a 64-bit <c>jlong</c>). The library is never
/// unloaded (it owns a window and threads for the life of the process). Not thread-safe by itself: <see cref="JabBridge"/> calls it from
/// one thread.
/// </summary>
internal sealed unsafe class NativeJabApi : IJabApi
{
    private const int MaxString = 1024;
    private const int ShortString = 256;

    private readonly delegate* unmanaged<void> _run;
    private readonly delegate* unmanaged<nint, int> _isJavaWindow;
    private readonly delegate* unmanaged<nint, int*, long*, int> _contextFromHwnd;
    private readonly delegate* unmanaged<int, long, nint> _hwndFromContext;
    private readonly delegate* unmanaged<int, long, int, int, long*, int> _contextAt;
    private readonly delegate* unmanaged<int, long, AccessibleContextInfo*, int> _contextInfo;
    private readonly delegate* unmanaged<int, long, int, long> _child;
    private readonly delegate* unmanaged<int, long, long> _parent;
    private readonly delegate* unmanaged<int, long, long, int> _isSameObject;
    private readonly delegate* unmanaged<int, long, char*, int, int> _virtualName;
    private readonly delegate* unmanaged<int, AccessBridgeVersionInfo*, int> _versionInfo;
    private readonly delegate* unmanaged<int, long, void> _release;

    private NativeJabApi(string path, nint library)
    {
        Source = path;
        _run = (delegate* unmanaged<void>)Export(library, "Windows_run");
        _isJavaWindow = (delegate* unmanaged<nint, int>)Export(library, "isJavaWindow");
        _contextFromHwnd = (delegate* unmanaged<nint, int*, long*, int>)Export(library, "getAccessibleContextFromHWND");
        _hwndFromContext = (delegate* unmanaged<int, long, nint>)Export(library, "getHWNDFromAccessibleContext");
        _contextAt = (delegate* unmanaged<int, long, int, int, long*, int>)Export(library, "getAccessibleContextAt");
        _contextInfo = (delegate* unmanaged<int, long, AccessibleContextInfo*, int>)Export(library, "getAccessibleContextInfo");
        _child = (delegate* unmanaged<int, long, int, long>)Export(library, "getAccessibleChildFromContext");
        _parent = (delegate* unmanaged<int, long, long>)Export(library, "getAccessibleParentFromContext");
        _isSameObject = (delegate* unmanaged<int, long, long, int>)Export(library, "isSameObject");
        _virtualName = (delegate* unmanaged<int, long, char*, int, int>)Export(library, "getVirtualAccessibleName");
        _versionInfo = (delegate* unmanaged<int, AccessBridgeVersionInfo*, int>)Export(library, "getVersionInfo");
        _release = (delegate* unmanaged<int, long, void>)Export(library, "releaseJavaObject");
    }

    public string Source { get; }

    public static NativeJabApi Load(string path)
    {
        nint library;
        try
        {
            library = NativeLibrary.Load(path); // full path: no DLL search order involved
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            throw new JabLoadException($"could not load {path}: {ex.Message}", ex);
        }

        return new NativeJabApi(path, library);
    }

    public void Run() => _run();

    public bool IsJavaWindow(long window) => _isJavaWindow((nint)window) != 0;

    public bool GetContextFromHwnd(long window, out int vmId, out long context)
    {
        int vm = 0;
        long ac = 0;
        var ok = _contextFromHwnd((nint)window, &vm, &ac) != 0;
        (vmId, context) = (vm, ac);
        return ok && ac != 0;
    }

    public long GetHwndFromContext(int vmId, long context) => _hwndFromContext(vmId, context);

    public bool GetContextAt(int vmId, long parent, int x, int y, out long context)
    {
        long ac = 0;
        var ok = _contextAt(vmId, parent, x, y, &ac) != 0;
        context = ac;
        return ok && ac != 0;
    }

    public bool GetContextInfo(int vmId, long context, out JabContextInfo info)
    {
        AccessibleContextInfo raw;
        if (_contextInfo(vmId, context, &raw) == 0)
        {
            info = null!;
            return false;
        }

        info = new JabContextInfo(
            Text(raw.name, MaxString), Text(raw.description, MaxString), Text(raw.role, ShortString), Text(raw.role_en_US, ShortString),
            Text(raw.states, ShortString), Text(raw.states_en_US, ShortString), raw.indexInParent, raw.childrenCount, raw.x, raw.y,
            raw.width, raw.height, raw.accessibleComponent != 0, raw.accessibleAction != 0, raw.accessibleSelection != 0, raw.accessibleText != 0);
        return true;
    }

    public long GetChild(int vmId, long context, int index) => _child(vmId, context, index);

    public long GetParent(int vmId, long context) => _parent(vmId, context);

    public bool IsSameObject(int vmId, long first, long second) => _isSameObject(vmId, first, second) != 0;

    public string? GetVirtualName(int vmId, long context)
    {
        var buffer = stackalloc char[MaxString];
        buffer[0] = '\0';
        return _virtualName(vmId, context, buffer, MaxString) != 0 && Text(buffer, MaxString) is { Length: > 0 } name ? name : null;
    }

    public bool GetVersionInfo(int vmId, out JabVersionInfo info)
    {
        AccessBridgeVersionInfo raw;
        if (_versionInfo(vmId, &raw) == 0)
        {
            info = null!;
            return false;
        }

        info = new JabVersionInfo(
            Text(raw.VMversion, ShortString), Text(raw.bridgeJavaClassVersion, ShortString), Text(raw.bridgeJavaDLLVersion, ShortString),
            Text(raw.bridgeWinDLLVersion, ShortString));
        return true;
    }

    public void Release(int vmId, long javaObject) => _release(vmId, javaObject);

    private static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out var address)
            ? address
            : throw new JabLoadException($"{NativeJabProvider.DllName} has no export '{name}' (outdated Java Access Bridge?)");

    /// <summary>A NUL-terminated <c>wchar_t</c> buffer of at most <paramref name="capacity"/> characters.</summary>
    private static string Text(char* buffer, int capacity)
    {
        var span = new ReadOnlySpan<char>(buffer, capacity);
        var end = span.IndexOf('\0');
        return new string(end < 0 ? span : span[..end]);
    }

    /// <summary><c>AccessibleContextInfo</c> (AccessBridgePackages.h): 6188 bytes, 4-byte aligned.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AccessibleContextInfo
    {
        public fixed char name[MaxString];
        public fixed char description[MaxString];
        public fixed char role[ShortString];
        public fixed char role_en_US[ShortString];
        public fixed char states[ShortString];
        public fixed char states_en_US[ShortString];
        public int indexInParent;
        public int childrenCount;
        public int x;
        public int y;
        public int width;
        public int height;
        public int accessibleComponent;
        public int accessibleAction;
        public int accessibleSelection;
        public int accessibleText;
        public int accessibleInterfaces;
    }

    /// <summary><c>AccessBridgeVersionInfo</c>.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AccessBridgeVersionInfo
    {
        public fixed char VMversion[ShortString];
        public fixed char bridgeJavaClassVersion[ShortString];
        public fixed char bridgeJavaDLLVersion[ShortString];
        public fixed char bridgeWinDLLVersion[ShortString];
    }
}
