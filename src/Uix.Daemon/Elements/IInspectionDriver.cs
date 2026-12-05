using Uix.Core.Drivers;
using Uix.Core.Snapshots;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Elements;

/// <summary>
/// An element as one driver reports it for the tree, the picker and the registry (ARCHITECTURE §6.3).
/// </summary>
/// <param name="Identity">Unique per element within the driver, stable for its lifetime (registry key together with the tech).</param>
/// <param name="Handle">The driver's native reference; only passed back to the same driver.</param>
/// <param name="Summary">Protocol view of the element; <see cref="NodeSummary.ElementId"/> is assigned by the router.</param>
/// <param name="NativeWindow">The element's own window handle (UIA attach points) or the attach window of an entry root; 0 = none.</param>
/// <param name="AttachHost">
/// For an entry root attached to a host element rather than a window (OCR, SPEC-PHASE5 §4.2): that host element as a node of the host
/// driver; takes precedence over <paramref name="NativeWindow"/> when the router builds the path.
/// </param>
/// <param name="IsSensitive">
/// A password or otherwise protected field (SPEC-PHASE4 §3.6: MSAA <c>STATE_SYSTEM_PROTECTED</c>, Java <c>password-text</c>): snapshots
/// mark it <c>password</c> and never put OCR text over it (invariant 19).
/// </param>
public sealed record InspectedNode(string Identity, object Handle, NodeSummary Summary, long NativeWindow = 0, INode? AttachHost = null, bool IsSensitive = false);

/// <summary>How strongly a foreign driver wants a window (SPEC-PHASE3 §3.2).</summary>
public enum ClaimLevel
{
    None,

    /// <summary>The driver sees the content in addition to UIA (CDP, MSAA): only on request, or stitched into the tree.</summary>
    Supplement,

    /// <summary>UIA cannot see the content in a useful way (Java): the driver wins hit tests without an explicit tech.</summary>
    Primary,
}

/// <param name="Stitch">The driver's entry roots appear as extra children of the window's UIA element (CDP, Java; not MSAA).</param>
public sealed record WindowClaim(ClaimLevel Level, bool Stitch)
{
    public static WindowClaim None { get; } = new(ClaimLevel.None, false);
}

/// <summary>A window the router asks claims for (cheap Win32 facts, no call into the target).</summary>
public sealed record WindowInfo(long Handle, int ProcessId, string ClassName);

/// <summary>
/// A native handle that must be released explicitly once the registry drops it (SPEC-PHASE3 §3.3, CLAUDE.md invariant 15),
/// e.g. a Java Access Bridge reference. The registry calls <see cref="Retain"/> when it stores the handle (a new entry or a
/// replacement; an equal handle that is already stored is neither retained nor released) and <see cref="Release"/> exactly once when
/// it drops it, so a driver can count the handles that use a native object. Neither call may block; the driver marshals the actual
/// release to its own thread.
/// </summary>
public interface IReleasableHandle
{
    void Release();

    /// <summary>The registry stores this handle (S17; default: nothing to count).</summary>
    void Retain()
    {
    }
}

/// <summary>
/// One driver as the router sees it (ARCHITECTURE §6.3): tree, properties, hit test and registration on top of the
/// selector driver (<see cref="SelectorDriver"/>). The host driver (UIA) answers <see cref="FromNativeWindowAsync"/>; foreign
/// drivers answer <see cref="ClaimAsync"/> and <see cref="GetEntryRootsAsync"/>. Failures use the driver-neutral exceptions
/// (<see cref="ElementStaleException"/>, <see cref="ElementAccessDeniedException"/>, <see cref="TimeoutException"/>).
/// </summary>
public interface IInspectionDriver
{
    string Tech { get; }

    /// <summary>The driver of the selector engine (same tech, same nodes).</summary>
    IDriver SelectorDriver { get; }

    /// <summary>State for <c>system.hello</c> (<c>driverStatus</c>).</summary>
    DriverStatus Status => new() { Tech = Tech, State = SelectorDriver.Availability.IsReady ? DriverState.Ready : DriverState.Unavailable, Detail = SelectorDriver.Availability.Reason };

    /// <summary>The driver's root (UIA: the desktop; foreign drivers: a virtual root, never shown in the tree).</summary>
    Task<InspectedNode> GetRootAsync(TreeView view, CancellationToken cancellationToken);

    Task<IReadOnlyList<InspectedNode>> GetChildrenAsync(object handle, TreeView view, CancellationToken cancellationToken);

    /// <summary>Path from the driver's root down to and including the element (foreign: root, entry root, …).</summary>
    Task<IReadOnlyList<InspectedNode>> GetPathAsync(object handle, TreeView view, CancellationToken cancellationToken);

    Task<InspectedNode> DescribeAsync(object handle, CancellationToken cancellationToken);

    Task<ElementPropertiesResult> GetPropertiesAsync(object handle, CancellationToken cancellationToken);

    /// <summary>The driver's element at a physical screen point, or <c>null</c>.</summary>
    Task<InspectedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken);

    /// <summary>The element with the keyboard focus (recorder, S27); default: the driver cannot tell.</summary>
    Task<InspectedNode?> FocusedAsync(CancellationToken cancellationToken) => Task.FromResult<InspectedNode?>(null);

    /// <summary>A node found by <see cref="SelectorDriver"/> as registrable element.</summary>
    InspectedNode FromSelectorNode(INode node);

    /// <summary>Fresh snapshot of an element as a node of <see cref="SelectorDriver"/> (generator, models).</summary>
    Task<INode> ToSelectorNodeAsync(object handle, CancellationToken cancellationToken);

    /// <summary>
    /// Whether this driver can ever claim a window as <see cref="ClaimLevel.Primary"/>. Drivers that only supplement UIA (CDP, MSAA)
    /// return <c>false</c>, so hit tests without a tech (picker hover) never ask them for claims.
    /// </summary>
    bool CanClaimPrimary => true;

    /// <summary>Foreign drivers: how strongly they want this window. Must be cheap; the router caches the answer.</summary>
    Task<WindowClaim> ClaimAsync(WindowInfo window, CancellationToken cancellationToken) => Task.FromResult(WindowClaim.None);

    /// <summary>Foreign drivers: the entry roots attached to exactly this window (stitched below its UIA element).</summary>
    Task<IReadOnlyList<InspectedNode>> GetEntryRootsAsync(long windowHandle, TreeView view, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InspectedNode>>([]);

    /// <summary>Host driver: its element of a window handle (attach point), or <c>null</c>.</summary>
    Task<InspectedNode?> FromNativeWindowAsync(long windowHandle, CancellationToken cancellationToken) => Task.FromResult<InspectedNode?>(null);

    /// <summary>
    /// The element and its subtree for <c>page.snapshot</c> (SPEC-PHASE5 §5). Tags are <see cref="InspectedNode"/>s or nodes of
    /// <see cref="SelectorDriver"/>. Default (MSAA, Java, OCR): a walk over <see cref="GetChildrenAsync"/> in the control view with
    /// interactivity from the vocabulary; it never reads values (only drivers with a bulk read know which fields are safe to read). A
    /// child that vanished is skipped, a child that does not answer marks the result incomplete. Without
    /// <paramref name="includeOffscreen"/> offscreen children are skipped with their subtree.
    /// </summary>
    Task<SnapshotSubtree> GetSubtreeAsync(object handle, bool includeOffscreen, CancellationToken cancellationToken) =>
        InspectionSnapshots.WalkAsync(this, handle, includeOffscreen, cancellationToken);

    /// <summary>
    /// Prepares watching an element (SPEC-PHASE5 §3.2): its group (top-level window, for debouncing and storm protection) and, with
    /// <paramref name="events"/>, a subscription that calls <paramref name="onEvent"/> on changes. Default: no events (the router
    /// polls), grouped by process.
    /// </summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    async Task<WatchTarget> WatchAsync(object handle, Action onEvent, bool events, CancellationToken cancellationToken)
    {
        var node = await DescribeAsync(handle, cancellationToken).ConfigureAwait(false);
        return new WatchTarget($"{Tech}:pid:{node.Summary.Pid}", null);
    }
}

/// <summary>The default snapshot walk of <see cref="IInspectionDriver.GetSubtreeAsync"/> (also for fakes that adjust its result).</summary>
public static class InspectionSnapshots
{
    /// <summary>See <see cref="IInspectionDriver.GetSubtreeAsync"/>.</summary>
    public static async Task<SnapshotSubtree> WalkAsync(IInspectionDriver driver, object handle, bool includeOffscreen, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var vocabulary = driver.SelectorDriver.Vocabulary;
        var root = ToSnapshotElement(driver.Tech, await driver.DescribeAsync(handle, cancellationToken).ConfigureAwait(false), vocabulary);
        var count = 1;
        var incomplete = false;
        var stack = new Stack<SnapshotElement>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            IReadOnlyList<InspectedNode> children;
            try
            {
                children = await driver.GetChildrenAsync(((InspectedNode)element.Tag!).Handle, TreeView.Control, cancellationToken).ConfigureAwait(false);
            }
            catch (ElementStaleException) when (!ReferenceEquals(element, root))
            {
                continue;
            }
            catch (TimeoutException) when (!ReferenceEquals(element, root))
            {
                incomplete = true;
                continue;
            }

            foreach (var child in children.Where(c => includeOffscreen || !c.Summary.IsOffscreen))
            {
                if (count >= MaxWalkedSnapshotElements)
                {
                    return new SnapshotSubtree(root, true);
                }

                count++;
                element.Children.Add(ToSnapshotElement(driver.Tech, child, vocabulary));
            }

            for (var i = element.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(element.Children[i]);
            }
        }

        return new SnapshotSubtree(root, incomplete);
    }


    /// <summary>Most elements the default walk visits (one call per element).</summary>
    public const int MaxWalkedSnapshotElements = 5000;

    /// <summary>A summary as snapshot element of the default walk (no states besides offscreen and password, never a value).</summary>
    private static SnapshotElement ToSnapshotElement(string tech, InspectedNode node, DriverVocabulary vocabulary) => new()
    {
        Tech = tech,
        Role = node.Summary.Role,
        Name = node.Summary.Name,
        Process = node.Summary.Process,
        ProcessId = node.Summary.Pid,
        Bounds = node.Summary.Rect is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null,
        States = (node.Summary.IsOffscreen ? SnapshotStates.Offscreen : SnapshotStates.None) | (node.IsSensitive ? SnapshotStates.Password : SnapshotStates.None),
        IsInteractive = vocabulary.IsInteractiveRole(node.Summary.Role),
        Tag = node,
    };
}

/// <summary>Live event registration of one watched element; disposing it removes the handlers (on the driver's own thread).</summary>
public interface IWatchSubscription : IAsyncDisposable
{
    /// <summary>False once the handlers ended without being disposed (e.g. a replaced worker); the watcher polls and subscribes again.</summary>
    bool IsAlive { get; }

    /// <summary>
    /// Whether the watched target answers (UIA: a <c>WM_NULL</c> probe of its top-level window). UIA delivers the events of all targets
    /// to a client process one after another, so a hung target delays the events of every other one (S24); while a target does not
    /// answer, the watcher also polls the evented elements. Default: always.
    /// </summary>
    Task<bool> IsRespondingAsync(CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <param name="Group">Key of the element's top-level window (or process); events are debounced and rate-limited per group.</param>
/// <param name="Subscription">Event handlers, <c>null</c> = no events (poll).</param>
public sealed record WatchTarget(string Group, IWatchSubscription? Subscription);

/// <summary>What the watch diff compares (SPEC-PHASE5 §3.3).</summary>
/// <param name="Node">Fresh summary of the watched element (registered).</param>
/// <param name="Children">One fingerprint per child (identity plus the fields a tree row shows), in order.</param>
public sealed record WatchState(NodeSummary Node, IReadOnlyList<string> Children);

/// <summary>Cheap window facts for the router (real implementation: Win32, never UIA; tests: fakes).</summary>
public interface IWindowProbe
{
    /// <summary>The deepest window under a physical screen point (overlays skipped), 0 = none.</summary>
    long WindowAt(int x, int y);

    /// <summary>The window and its ancestors up to the top-level window (inclusive), innermost first; empty if it is gone.</summary>
    IReadOnlyList<long> WindowAndAncestors(long handle);

    /// <summary>Facts of a live window, <c>null</c> if it no longer exists.</summary>
    WindowInfo? Describe(long handle);
}

/// <summary>
/// A tech that has no driver, or whose driver is not ready (→ <c>UnsupportedTech</c>, -32007; SPEC-PHASE3 §3.5).
/// </summary>
public sealed class UnsupportedTechException(string message) : Exception(message);
