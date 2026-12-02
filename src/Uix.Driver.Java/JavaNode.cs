using Uix.Core.Drivers;

namespace Uix.Driver.Java;

/// <summary>Snapshot of one Java element (bounds already in physical pixels).</summary>
/// <param name="VirtualName"><c>getVirtualAccessibleName</c>; <c>null</c> if not read (only on demand) or empty.</param>
/// <param name="States"><c>states_en_US</c> (e.g. <c>enabled,focusable,visible,showing</c>).</param>
/// <param name="PathKey">Child indices from the top-level context of <paramref name="Window"/> (<c>""</c> = the root itself).</param>
public sealed record JavaElementInfo(
    int VmId,
    long Window,
    string PathKey,
    int ProcessId,
    string? ProcessName,
    string Role,
    string? Name,
    string? Description,
    string? VirtualName,
    string LocalizedRole,
    string States,
    string LocalizedStates,
    int IndexInParent,
    int ChildCount,
    NodeBounds? Bounds,
    NodeBounds ReportedBounds,
    bool Component,
    bool Action,
    bool Selection,
    bool Text)
{
    /// <summary>The element is shown on screen (<c>showing</c>); hidden ones are offscreen (SPEC-PHASE3 §4.5).</summary>
    public bool IsShowing => JavaVocabulary.States(States).Contains("showing");

    public bool IsOffscreen => !IsShowing || Bounds is not { IsEmpty: false };

    public bool IsRoot => PathKey.Length == 0;
}

/// <summary>A Java element as the selector engine sees it: a snapshot plus its handle.</summary>
public sealed class JavaNode : INode
{
    internal JavaNode(JavaElementInfo? info, JavaHandle handle)
    {
        Info = info;
        Handle = handle;
    }

    /// <summary>The snapshot; <c>null</c> for the driver root.</summary>
    public JavaElementInfo? Info { get; }

    public JavaHandle Handle { get; }

    public string Tech => JavaDriver.TechName;

    public string Role => Info?.Role ?? "#root";

    public string Identity => Handle.Identity;

    public NodeBounds? Bounds => Info is { IsShowing: true } info ? info.Bounds : null;

    public bool IsOffscreen => Info?.IsOffscreen ?? true;

    public bool IsDriverRoot => Info is null;

    /// <summary>The root context of a Java top-level window (an entry root, SPEC-PHASE3 §3.1).</summary>
    public bool IsEntryRoot => Info is { IsRoot: true };

    /// <summary>Entry roots carry the window they are attached to (SPEC-PHASE3 §3.4).</summary>
    public long NativeWindow => IsEntryRoot ? Info!.Window : 0;

    public string? GetAttribute(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Info is null)
        {
            return null;
        }

        return key.ToLowerInvariant() switch
        {
            JavaVocabulary.Name => Info.Name,
            JavaVocabulary.Description => Info.Description,
            JavaVocabulary.VirtualName => Info.VirtualName,
            JavaVocabulary.Process => Info.ProcessName,
            _ => null,
        };
    }

    public override string ToString() => $"java {Role} {Identity}";
}

/// <summary>
/// Reference to a Java element for the registry (SPEC-PHASE3 §3.3). Equality is by identity: re-registering the same element is no
/// replacement. A handle points at its canonical <see cref="JavaObject"/>; the registry <see cref="Retain"/>s the handle it stores and
/// <see cref="Release"/>s it when it drops it (eviction, stale, clear), which pins and unpins the object – the driver releases the JNI
/// reference on the call thread once no handle pins it (CLAUDE.md invariant 15). A handle whose object was released is stale.
/// </summary>
public sealed class JavaHandle : IEquatable<JavaHandle>
{
    private const int Fresh = 0;
    private const int Pinned = 1;
    private const int Dropped = 2;
    private const int Pinning = 3;

    private readonly JavaObjectTable? _table;
    private int _state;

    internal JavaHandle(JavaObjectTable? table, JavaObject? target, int processId)
    {
        _table = table;
        Object = target;
        ProcessId = processId;
    }

    /// <summary>The driver root: no object.</summary>
    internal static JavaHandle DriverRoot { get; } = new(null, null, 0);

    internal JavaObject? Object { get; }

    public string Identity => Object?.Identity ?? "#java";

    public int VmId => Object?.VmId ?? 0;

    public int ProcessId { get; }

    public bool IsDriverRoot => Object is null;

    /// <summary>Whether the registry holds this handle (tests).</summary>
    public bool IsPinned => Volatile.Read(ref _state) == Pinned;

    /// <summary>Whether the JNI reference behind the handle was given back (the handle is stale then).</summary>
    public bool IsReleased => Object?.Released ?? false;

    /// <summary>
    /// The registry stores this handle: pins its object (any thread, never blocks). One-shot: a handle is pinned at most once; a handle
    /// that was released stays unpinned (the registry stores a new handle instead). A <see cref="Release"/> racing with this call is
    /// undone here (state <c>Pinning</c>), so a pin never outlives its handle.
    /// </summary>
    public void Retain()
    {
        if (Object is null || Interlocked.CompareExchange(ref _state, Pinning, Fresh) != Fresh)
        {
            return;
        }

        var pinned = _table!.TryPin(Object); // false: released meanwhile, the handle is stale
        if (Interlocked.CompareExchange(ref _state, pinned ? Pinned : Dropped, Pinning) != Pinning && pinned)
        {
            _table.Unpin(Object); // released while pinning
        }
    }

    /// <summary>The registry drops this handle: unpins its object (any thread, never blocks); later uses are stale once released.</summary>
    public void Release()
    {
        if (Object is not null && Interlocked.Exchange(ref _state, Dropped) == Pinned)
        {
            _table!.Unpin(Object); // a release during Pinning is undone by Retain
        }
    }

    public bool Equals(JavaHandle? other) => other is not null && (ReferenceEquals(this, other) || Identity == other.Identity);

    public override bool Equals(object? obj) => Equals(obj as JavaHandle);

    public override int GetHashCode() => Identity.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => $"java {Identity}";
}
