using System.Globalization;
using Uix.Core.Drivers;

namespace Uix.Driver.Msaa;

/// <summary>Where a structural path starts: the window's client object (<c>OBJID_CLIENT</c>) or its window object (<c>OBJID_WINDOW</c>).</summary>
public enum MsaaRootKind
{
    Client,
    Window,
}

/// <summary>
/// Structural locator of an MSAA element (pure data, SPEC-PHASE3 §3.3): the nearest window, the root object of that window, the
/// indices into <c>AccessibleChildren</c> from there, and the child id of a simple element. Paths never cross a window: a child
/// object that is the window object of another HWND starts a new path there (<c>Window</c> root), its client object is that
/// window's <c>Client</c> root – so the same element always gets the same path, whichever window it was reached from.
/// </summary>
/// <param name="Steps">Child indices separated by <c>/</c>; empty = the root object itself.</param>
/// <param name="ChildId">Simple element of the object at <see cref="Steps"/>; 0 = the object itself (<c>CHILDID_SELF</c>).</param>
public sealed record MsaaPath(long Window, MsaaRootKind Root, string Steps, int ChildId)
{
    public static MsaaPath ClientOf(long window) => new(window, MsaaRootKind.Client, "", 0);

    public static MsaaPath WindowObjectOf(long window) => new(window, MsaaRootKind.Window, "", 0);

    /// <summary>The root object of a window (an entry root when it is the client).</summary>
    public bool IsRoot => Steps.Length == 0 && ChildId == 0;

    public bool IsSimple => ChildId != 0;

    public MsaaPath Child(int index) => this with { Steps = Steps.Length == 0 ? Index(index) : Steps + "/" + Index(index), ChildId = 0 };

    public MsaaPath Simple(int childId) => this with { ChildId = childId };

    /// <summary>The object that holds a simple element (itself for objects).</summary>
    public MsaaPath Object => ChildId == 0 ? this : this with { ChildId = 0 };

    public IReadOnlyList<int> StepIndices => Steps.Length == 0 ? [] : Steps.Split('/').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>Paths of the root and every object on the way down to (and including) this element.</summary>
    public IReadOnlyList<MsaaPath> Prefixes()
    {
        var result = new List<MsaaPath> { this with { Steps = "", ChildId = 0 } };
        var current = result[0];
        foreach (var step in StepIndices)
        {
            current = current.Child(step);
            result.Add(current);
        }

        if (ChildId != 0)
        {
            result.Add(this);
        }

        return result;
    }

    /// <summary>Path identity: <c>w&lt;hwnd&gt;/client/2/0#3</c>.</summary>
    public string Key =>
        $"w{Window:X}/{(Root == MsaaRootKind.Client ? "client" : "window")}{(Steps.Length > 0 ? "/" + Steps : "")}{(ChildId != 0 ? "#" + ChildId.ToString(CultureInfo.InvariantCulture) : "")}";

    public override string ToString() => Key;

    private static string Index(int index) => index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Snapshot of one MSAA element. <see cref="Identity"/> follows SPEC-PHASE3 §3.3: the IA2 <c>uniqueID</c> (unique within its window)
/// if the object has one, else the structural path (window + child id for simple elements); entry roots always use their path.
/// </summary>
public sealed record MsaaElementInfo(
    MsaaPath Path,
    string Identity,
    int ProcessId,
    string? ProcessName,
    string WindowClass,
    string Role,
    int RoleValue,
    string? Name,
    string? Value,
    string? Description,
    int State,
    NodeBounds? Bounds,
    int ChildCount,
    int? Ia2UniqueId,
    int? Ia2Role,
    IReadOnlyList<KeyValuePair<string, string>> Attributes)
{
    public bool IsOffscreen => Bounds is not { IsEmpty: false } || (State & (MsaaVocabulary.StateInvisible | MsaaVocabulary.StateOffscreen)) != 0;

    public string? GetAttribute(string name)
    {
        foreach (var (key, value) in Attributes)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>An MSAA element as the selector engine sees it: a snapshot plus its (not yet bound) handle.</summary>
public sealed class MsaaNode : INode
{
    internal MsaaNode(MsaaElementInfo? info, MsaaHandle handle)
    {
        Info = info;
        Handle = handle;
    }

    /// <summary>The snapshot; <c>null</c> for the driver root.</summary>
    public MsaaElementInfo? Info { get; }

    public MsaaHandle Handle { get; }

    public string Tech => MsaaDriver.TechName;

    public string Role => Info?.Role ?? "#root";

    public string Identity => Handle.Identity;

    public NodeBounds? Bounds => Info?.Bounds;

    public bool IsOffscreen => Info?.IsOffscreen ?? true;

    public bool IsDriverRoot => Info is null;

    public bool IsEntryRoot => Info is { Path.IsRoot: true };

    /// <summary>Entry roots carry the window they are attached to (SPEC-PHASE3 §3.4).</summary>
    public long NativeWindow => IsEntryRoot ? Info!.Path.Window : 0;

    public IReadOnlyList<string> NamespacedKeys =>
        Info is null
            ? []
            : Info.Attributes.Select(a => a.Key).Where(MsaaVocabulary.IsAddressable).Select(k => MsaaVocabulary.AttrPrefix + k).ToArray();

    public string? GetAttribute(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Info is null)
        {
            return null;
        }

        if (key.StartsWith(MsaaVocabulary.AttrPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Info.GetAttribute(key[MsaaVocabulary.AttrPrefix.Length..]);
        }

        return key.ToLowerInvariant() switch
        {
            MsaaVocabulary.Name => Info.Name,
            MsaaVocabulary.Value => Info.Value,
            MsaaVocabulary.Description => Info.Description,
            MsaaVocabulary.Class => Info.WindowClass.Length > 0 ? Info.WindowClass : null,
            MsaaVocabulary.ChildId => Info.Path.ChildId != 0 ? Info.Path.ChildId.ToString(CultureInfo.InvariantCulture) : null,
            MsaaVocabulary.Process => Info.ProcessName,
            _ => null,
        };
    }

    public override string ToString() => $"msaa {Role} {Identity}";
}

/// <summary>
/// Reference to an MSAA element for the registry (SPEC-PHASE3 §3.3). Equality is by value (identity, path, process): re-registering
/// the same element is no replacement. The <c>IAccessible</c> reference is bound lazily on first use, on the STA lane of the
/// element's process, and kept by that lane's <see cref="MsaaContext"/>; <see cref="Release"/> (registry eviction, stale, clear)
/// hands it back to that lane (CLAUDE.md invariant 15). A handle whose apartment is gone (worker abandoned, lane closed) is resolved
/// again through its path; if the element there is a different one, it is stale. Only elements with an object identity (IA2
/// <c>uniqueID</c>, or a simple element of such an object) are bound: an element identified by its path <b>is</b> whatever sits at
/// that path, so a kept reference could follow a moved object while the path already names another one (review S16).
/// </summary>
public sealed class MsaaHandle : IEquatable<MsaaHandle>
{
    private readonly Lock _gate = new();
    private readonly MsaaDriver? _driver;
    private MsaaContext? _owner;
    private long _ref;
    private bool _released;

    internal MsaaHandle(MsaaDriver? driver, MsaaPath? path, string identity, int processId, string role, int? uniqueId)
    {
        _driver = driver;
        Path = path;
        Identity = identity;
        ProcessId = processId;
        Role = role;
        UniqueId = uniqueId;
    }

    /// <summary>The driver root: no path, nothing to bind.</summary>
    internal static MsaaHandle DriverRoot { get; } = new(null, null, "#msaa", 0, "#root", null);

    /// <summary><c>null</c> for the driver root.</summary>
    public MsaaPath? Path { get; }

    public string Identity { get; }

    public int ProcessId { get; }

    /// <summary>Role when the handle was made (checked when the element is resolved again through its path).</summary>
    public string Role { get; }

    /// <summary>IA2 <c>uniqueID</c> when known (checked when resolved again).</summary>
    public int? UniqueId { get; }

    public bool IsDriverRoot => Path is null;

    /// <summary>Identified by the object (IA2 <c>uniqueID</c>), not by its place: only such handles keep a bound reference.</summary>
    public bool HasObjectIdentity => Identity.Contains("/ia2:", StringComparison.Ordinal);

    /// <summary>Whether an <c>IAccessible</c> reference is bound right now, in an apartment that still exists (tests).</summary>
    public bool IsBound
    {
        get
        {
            lock (_gate)
            {
                return _owner is { IsDisposed: false };
            }
        }
    }

    /// <summary>Whether the registry gave the handle up (later uses resolve temporarily and never bind again).</summary>
    public bool IsReleased
    {
        get
        {
            lock (_gate)
            {
                return _released;
            }
        }
    }

    /// <summary>Gives the bound reference back to the lane that owns it (any thread, never blocks). Later uses resolve temporarily.</summary>
    public void Release()
    {
        MsaaContext? owner;
        long id;
        lock (_gate)
        {
            _released = true;
            (owner, id) = (_owner, _ref);
            _owner = null;
        }

        if (owner is not null)
        {
            owner.EnqueueRelease(id);
            _driver?.WakeForRelease(owner);
        }
    }

    /// <summary>The reference bound in <paramref name="context"/>, or 0 if the handle is bound elsewhere or not at all.</summary>
    internal long BoundIn(MsaaContext context)
    {
        lock (_gate)
        {
            return ReferenceEquals(_owner, context) && !context.IsDisposed ? _ref : 0;
        }
    }

    /// <summary>
    /// Binds the handle to a reference kept by <paramref name="context"/> (owner thread). Returns <c>false</c> if the handle was
    /// released meanwhile (the caller releases the reference again). A previous binding in another apartment is handed back there.
    /// </summary>
    internal bool TryBind(MsaaContext context, long reference)
    {
        MsaaContext? previous;
        long previousRef;
        lock (_gate)
        {
            if (_released)
            {
                return false;
            }

            (previous, previousRef) = (_owner, _ref);
            (_owner, _ref) = (context, reference);
        }

        if (previous is not null && !ReferenceEquals(previous, context))
        {
            previous.EnqueueRelease(previousRef);
            _driver?.WakeForRelease(previous);
        }

        return true;
    }

    /// <summary>Forgets a binding whose reference turned out to be dead (the context still releases it).</summary>
    internal void Unbind(MsaaContext context)
    {
        long id;
        lock (_gate)
        {
            if (!ReferenceEquals(_owner, context))
            {
                return;
            }

            id = _ref;
            _owner = null;
        }

        context.EnqueueRelease(id);
    }

    public bool Equals(MsaaHandle? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Identity == other.Identity && ProcessId == other.ProcessId && Equals(Path, other.Path)));

    public override bool Equals(object? obj) => Equals(obj as MsaaHandle);

    public override int GetHashCode() => HashCode.Combine(Identity, ProcessId, Path);

    public override string ToString() => $"msaa {Identity}";
}
