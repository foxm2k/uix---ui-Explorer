namespace Uix.Driver.Java.Jab;

/// <summary>
/// The Java Access Bridge (<c>WindowsAccessBridge-64.dll</c>) as plain synchronous calls with plain data (SPEC-PHASE3 §8,
/// ARCHITECTURE §14.6). Everything the driver needs from the bridge goes through this interface, so the implementation can move
/// into a helper process later without touching the driver (e.g. for 32-bit JVMs).
/// <list type="bullet">
/// <item><see cref="Run"/> is called once, on the pump thread (a thread with a Win32 message loop that stays alive).</item>
/// <item>All other calls come from one call thread at a time (the bridge serializes them globally anyway; probe §14.3).</item>
/// <item>Every returned Java object (<c>JOBJECT64</c>, a JNI global reference in the JVM) belongs to the caller and must be given
/// back with <see cref="Release"/> exactly once (CLAUDE.md invariant 15). <see cref="GetContextInfo"/> and the other reads return no
/// references.</item>
/// <item>Calls can block for as long as the target JVM's event dispatch thread is blocked; there is no timeout in the DLL.</item>
/// </list>
/// </summary>
public interface IJabApi
{
    /// <summary>Where the bridge came from (DLL path, or a test name).</summary>
    string Source { get; }

    /// <summary><c>Windows_run</c>: starts the bridge on the calling thread, which must pump messages afterwards.</summary>
    void Run();

    /// <summary><c>isJavaWindow</c>: the window belongs to a JVM with an active Access Bridge.</summary>
    bool IsJavaWindow(long window);

    /// <summary><c>getAccessibleContextFromHWND</c>: the root context of a Java top-level window (a new reference).</summary>
    bool GetContextFromHwnd(long window, out int vmId, out long context);

    /// <summary><c>getHWNDFromAccessibleContext</c>: the window of a top-level context, 0 for other contexts.</summary>
    long GetHwndFromContext(int vmId, long context);

    /// <summary><c>getAccessibleContextAt</c>: the context at a point in Java's screen coordinates below <paramref name="parent"/> (a new reference).</summary>
    bool GetContextAt(int vmId, long parent, int x, int y, out long context);

    /// <summary><c>getAccessibleContextInfo</c> (no reference).</summary>
    bool GetContextInfo(int vmId, long context, out JabContextInfo info);

    /// <summary><c>getAccessibleChildFromContext</c>: a new reference, 0 if there is none.</summary>
    long GetChild(int vmId, long context, int index);

    /// <summary><c>getAccessibleParentFromContext</c>: a new reference, 0 for a top-level context.</summary>
    long GetParent(int vmId, long context);

    /// <summary><c>isSameObject</c>: two references name the same Java object.</summary>
    bool IsSameObject(int vmId, long first, long second);

    /// <summary><c>getVirtualAccessibleName</c>: the name the bridge computes (e.g. from a label), <c>null</c> if none.</summary>
    string? GetVirtualName(int vmId, long context);

    /// <summary><c>getVersionInfo</c> of a JVM.</summary>
    bool GetVersionInfo(int vmId, out JabVersionInfo info);

    /// <summary><c>releaseJavaObject</c>: gives a reference back to its JVM.</summary>
    void Release(int vmId, long javaObject);
}

/// <summary><c>AccessibleContextInfo</c> as plain data; coordinates as the JVM reports them (JDK 23: physical pixels).</summary>
public sealed record JabContextInfo(
    string Name,
    string Description,
    string Role,
    string RoleEnUs,
    string States,
    string StatesEnUs,
    int IndexInParent,
    int ChildrenCount,
    int X,
    int Y,
    int Width,
    int Height,
    bool Component,
    bool Action,
    bool Selection,
    bool Text);

/// <summary><c>AccessBridgeVersionInfo</c>.</summary>
public sealed record JabVersionInfo(string VmVersion, string BridgeJavaClassVersion, string BridgeJavaDllVersion, string BridgeWinDllVersion);

/// <summary>Finds and loads a Java Access Bridge (production: <see cref="NativeJabProvider"/>; tests: a fake).</summary>
public interface IJabProvider
{
    /// <summary>Path of the bridge DLL, or <c>null</c> if there is none (cheap: file checks only, nothing is loaded).</summary>
    string? Locate();

    /// <summary>Loads the bridge from <paramref name="path"/>; throws <see cref="JabLoadException"/> with the reason.</summary>
    IJabApi Load(string path);
}

/// <summary>The bridge DLL could not be loaded (wrong architecture, missing exports, …).</summary>
public sealed class JabLoadException(string message, Exception? inner = null) : Exception(message, inner);
