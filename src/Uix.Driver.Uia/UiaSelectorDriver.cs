using FlaUI.Core.Definitions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;

namespace Uix.Driver.Uia;

/// <summary>Snapshot of a UIA element for the selector engine; attribute reads never call UIA.</summary>
public sealed class UiaNode(LocatedElement element) : INode
{
    public LocatedElement Element { get; } = element ?? throw new ArgumentNullException(nameof(element));

    public string Tech => UiaDriver.TechName;

    public string Role => Element.Info.Role;

    public string Identity => Element.IdentityKey;

    public NodeBounds? Bounds => Element.Info.Bounds is { } r ? new NodeBounds(r.X, r.Y, r.Width, r.Height) : null;

    public bool IsOffscreen => Element.Info.IsOffscreen;

    public long NativeWindow => Element.NativeElement is UiaElementHandle handle ? handle.WindowHandle : 0;

    public string? GetAttribute(string key) => key switch
    {
        UiaVocabulary.AutomationId => Element.Info.AutomationId,
        UiaVocabulary.Name => Element.Info.Name,
        UiaVocabulary.LabeledBy => Element.Info.LabeledBy,
        UiaVocabulary.ClassName => Element.Info.ClassName,
        UiaVocabulary.FrameworkId => Element.Info.FrameworkId,
        UiaVocabulary.Process => Element.Info.ProcessName,
        _ => null,
    };
}

/// <summary>
/// UIA vocabulary (SPEC §5.2): roles = lower-case ControlType names, keys <c>aid, name, labeledby, class, fw, process</c>
/// (<c>labeledby</c> from S12a: the name of the element's UIA <c>LabeledBy</c> label, SPEC-PHASE2 §4.4).
/// </summary>
public static partial class UiaVocabulary
{
    public const string AutomationId = "aid";
    public const string Name = "name";
    public const string LabeledBy = "labeledby";
    public const string ClassName = "class";
    public const string FrameworkId = "fw";
    public const string Process = "process";

    /// <summary>
    /// Control types a user acts on (SPEC-PHASE5 §5.1: they get an <c>elementId</c> in snapshots), including the selection containers
    /// (list, tree, tab, data grid, combo box) that items and summary lines refer to.
    /// </summary>
    public static IReadOnlyList<string> InteractiveRoles { get; } =
    [
        "button", "splitbutton", "hyperlink", "menuitem", "tabitem", "listitem", "treeitem", "checkbox", "radiobutton", "combobox",
        "edit", "document", "slider", "spinner", "dataitem", "headeritem", "list", "tree", "tab", "datagrid", "calendar",
    ];

    public static DriverVocabulary Instance { get; } = new(
        Enum.GetValues<ControlType>().Select(UiaRoles.FromControlType),
        [AutomationId, Name, LabeledBy, ClassName, FrameworkId, Process],
        caseInsensitive: true,
        interactiveRoles: InteractiveRoles);

    /// <summary>Process of every UWP frame window (the app content runs in its own process below it).</summary>
    public const string UwpFrameHost = "ApplicationFrameHost.exe";

    /// <summary>
    /// Generator rules (SPEC §5.5, SPEC-PHASE2 §5.1): target keys <c>aid → name → labeledby → class</c>; spatial anchors are
    /// <c>text</c> elements identified by <c>aid</c> or <c>name</c>; anchor = top-level window with <c>process</c>
    /// plus <c>aid</c> or <c>class</c> (else <c>name</c>). UWP: the top-level window belongs to ApplicationFrameHost.exe,
    /// so the anchor is the app's content window below it (first window of another process); the frame keeps only its
    /// <c>class</c>.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = [AutomationId, Name, LabeledBy, ClassName],
        AnchorBaseKeys = [Process],
        AnchorKeys = [AutomationId, ClassName, Name],
        FrameKeys = [ClassName],
        FindAnchor = FindUwpAnchor,
        IsVolatile = IsVolatileValue,
        LabelRoles = ["text"],
        LabelKeys = [AutomationId, Name],
    };

    /// <summary>
    /// Generic heuristic plus index-based AutomationIds of common-controls proxies ("ListViewItem-0", "TreeViewItem-12"),
    /// which change whenever items are inserted or sorted.
    /// </summary>
    internal static bool IsVolatileValue(string key, string value) =>
        ValueStability.LooksVolatile(value) || (key == AutomationId && IndexedItemId().IsMatch(value));

    [System.Text.RegularExpressions.GeneratedRegex(@"^(ListViewItem|TreeViewItem|HeaderItem|ListBoxItem|Item)-\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex IndexedItemId();

    internal static int FindUwpAnchor(IReadOnlyList<INode> chain)
    {
        if (chain.Count == 0 || !string.Equals(chain[0].GetAttribute(Process), UwpFrameHost, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        for (var i = 1; i < chain.Count; i++)
        {
            if (chain[i].Role == "window" && chain[i].GetAttribute(Process) is { Length: > 0 } process &&
                !string.Equals(process, UwpFrameHost, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0; // e.g. the frame's own title bar buttons
    }
}

/// <summary>
/// The UIA <see cref="IDriver"/> of the selector engine. Searches run in the Control View, like the tree and the picker:
/// <c>&gt;</c> uses the cached control-view children, <c>&gt;&gt;</c> one cached UIA search whose tree filter carries
/// <c>IsControlElement</c>, the role's ControlType and every case-sensitive <c>=</c> filter on <c>aid/name/class/fw</c>
/// (SPEC §5.5: exact filters are delegated) and reports the nesting of the hits. Everything else is checked by the engine.
/// <para>
/// The top-level windows of the desktop come from <see cref="UiaDriver.GetTopLevelWindowsAsync"/> (Win32 enumeration, one
/// UIA call per window on its process lane), and a <c>&gt;&gt;</c> search from the desktop is split into one search per
/// window. Both run in parallel on the windows' process lanes (at most <see cref="MaxParallelWindows"/> at a time; the result
/// keeps the window order), so no single UIA call covers the whole desktop and a hung application does not hold up the
/// others: a window that does not answer a <c>WM_NULL</c> probe, or whose process lane is stuck, is skipped at once. Skipped and timed-out contexts are
/// reported in <see cref="FindResult.Skipped"/> instead of failing the selector; vanished and UIPI-protected contexts simply
/// have no candidates.
/// </para>
/// </summary>
public sealed class UiaSelectorDriver(UiaDriver driver, TimeSpan? callTimeout = null) : IDriver
{
    /// <summary>Top-level windows searched at the same time by a desktop-wide <c>&gt;&gt;</c>.</summary>
    public const int MaxParallelWindows = UiaDriver.MaxParallelWindows;

    private string? _rootIdentity;

    public string Tech => UiaDriver.TechName;

    public DriverVocabulary Vocabulary => UiaVocabulary.Instance;

    public GeneratorProfile Generation => UiaVocabulary.Generation;

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        var uia = node as UiaNode ?? throw new ArgumentException($"Not a UIA node: {node?.GetType().Name ?? "null"}.", nameof(node));
        // With labels: the path feeds the model (all keys with a value) and the generator.
        var path = await driver.GetPathAsync(uia.Element.NativeElement, UiaTreeView.Control, callTimeout, cancellationToken, withLabels: true).ConfigureAwait(false);
        // Top-level windows never carry a label in searches (they come from the Win32 enumeration), so the model must not
        // offer one either: a window[labeledby=…] segment could never match.
        return path.Select((e, i) => (INode)new UiaNode(i == 1 && e.Info.LabeledBy is not null ? e with { Info = e.Info with { LabeledBy = null } } : e)).ToArray();
    }

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, Tech);

    /// <summary>Host side of SPEC-PHASE3 §3.4: the UIA element of a window handle (attach point of a foreign entry root).</summary>
    public async ValueTask<INode?> FromNativeWindowAsync(long handle, CancellationToken cancellationToken) =>
        await driver.ElementFromHandleAsync((nint)handle, callTimeout, cancellationToken).ConfigureAwait(false) is { } located ? new UiaNode(located) : null;

    public async ValueTask<INode> GetRootAsync(CancellationToken cancellationToken)
    {
        var root = new UiaNode(await driver.GetRootAsync(callTimeout, cancellationToken).ConfigureAwait(false));
        _rootIdentity = root.Identity;
        return root;
    }

    public ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken) =>
        FindAsync(context, segment, combinator, [], cancellationToken);

    /// <summary>
    /// <paramref name="keys"/>: <c>labeledby</c> there (or as a filter of the segment) reads every candidate's label name
    /// (one extra round trip per labelled element, SPEC-PHASE2 §4.4). Top-level windows never carry labels.
    /// </summary>
    public async ValueTask<FindResult> FindAsync(
        INode context, Segment segment, Combinator combinator, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(keys);
        var node = context as UiaNode ?? throw new ArgumentException($"Not a UIA node: {context.GetType().Name}.", nameof(context));
        var skipped = new List<string>();
        var withLabels = keys.Contains(UiaVocabulary.LabeledBy, StringComparer.OrdinalIgnoreCase) ||
                         segment.Filters.Any(f => UiaVocabulary.Instance.CanonicalKey(f.Key) == UiaVocabulary.LabeledBy);

        var isRoot = node.Identity == _rootIdentity;
        if (combinator == Combinator.Child)
        {
            var children = isRoot
                ? await TopLevelWindowsAsync(skipped, cancellationToken).ConfigureAwait(false)
                : await SearchAsync(node.Element, () => driver.GetChildrenAsync(
                    node.Element.NativeElement, UiaTreeView.Control, callTimeout, cancellationToken, checkIntegrity: false, withLabels), skipped).ConfigureAwait(false);
            return new FindResult(children, skipped);
        }

        var criteria = CriteriaFor(segment) with { WithLabels = withLabels };
        if (!isRoot)
        {
            var (hits, containers) = await SearchTreeAsync(node.Element, criteria, optional: false, skipped, cancellationToken).ConfigureAwait(false);
            return new FindResult(hits, skipped, containers);
        }

        // Desktop: each top-level window (a candidate itself, the engine filters it) followed by its descendants = document order.
        var windows = await TopLevelWindowsAsync(skipped, cancellationToken).ConfigureAwait(false);
        var perWindow = new (IReadOnlyList<UiaNode> Hits, IReadOnlyList<int> Containers, List<string> Skipped)[windows.Count];
        using (var throttle = new SemaphoreSlim(MaxParallelWindows))
        {
            await Task.WhenAll(windows.Select(async (window, i) =>
            {
                await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var windowSkipped = new List<string>();
                    var (hits, containers) = await SearchTreeAsync(window.Element, criteria, optional: true, windowSkipped, cancellationToken).ConfigureAwait(false);
                    perWindow[i] = (hits, containers, windowSkipped);
                }
                finally
                {
                    throttle.Release();
                }
            })).ConfigureAwait(false);
        }

        var candidates = new List<INode>();
        var nesting = new List<int>();
        for (var i = 0; i < windows.Count; i++)
        {
            var windowIndex = candidates.Count;
            candidates.Add(windows[i]);
            nesting.Add(-1);
            var (hits, containers, windowSkipped) = perWindow[i];
            candidates.AddRange(hits);
            nesting.AddRange(containers.Select(c => c < 0 ? windowIndex : windowIndex + 1 + c));
            skipped.AddRange(windowSkipped);
        }

        return new FindResult(candidates, skipped, nesting);
    }

    private async Task<IReadOnlyList<UiaNode>> TopLevelWindowsAsync(List<string> skipped, CancellationToken cancellationToken)
    {
        var windows = await driver.GetTopLevelWindowsAsync(callTimeout, cancellationToken).ConfigureAwait(false);
        skipped.AddRange(windows.Where(w => w.Skipped is not null).Select(w => w.Skipped!));
        return windows.Where(w => w.Element is not null).Select(w => new UiaNode(w.Element!)).ToArray();
    }

    private async Task<(IReadOnlyList<UiaNode> Hits, IReadOnlyList<int> Containers)> SearchTreeAsync(
        LocatedElement context, UiaSearchCriteria criteria, bool optional, List<string> skipped, CancellationToken cancellationToken)
    {
        try
        {
            var found = await driver.FindDescendantTreeAsync(context.NativeElement, criteria, callTimeout, cancellationToken, optional).ConfigureAwait(false);
            return (found.Elements.Select(e => new UiaNode(e)).ToArray(), found.Containers);
        }
        catch (Exception ex) when (ex is ElementStaleException or ElementAccessDeniedException)
        {
            return ([], []); // vanished or out of reach (UIPI): simply no candidates
        }
        catch (TimeoutException)
        {
            skipped.Add(Describe(context.Info));
            return ([], []);
        }
    }

    private static async Task<IReadOnlyList<UiaNode>> SearchAsync(
        LocatedElement context, Func<Task<IReadOnlyList<LocatedElement>>> search, List<string> skipped)
    {
        try
        {
            return (await search().ConfigureAwait(false)).Select(e => new UiaNode(e)).ToArray();
        }
        catch (Exception ex) when (ex is ElementStaleException or ElementAccessDeniedException)
        {
            return []; // vanished or out of reach (UIPI): simply no candidates
        }
        catch (TimeoutException)
        {
            skipped.Add(Describe(context.Info));
            return [];
        }
    }

    private static string Describe(UiaElementInfo info) =>
        $"{info.Role}{(info.Name is { } name ? $" '{name}'" : "")} ({info.ProcessName ?? "?"}[{info.ProcessId}]) did not respond";

    /// <summary>Native pre-filter: ControlType of a known role plus case-sensitive <c>=</c> filters on UIA properties.</summary>
    internal static UiaSearchCriteria CriteriaFor(Segment segment)
    {
        ControlType? controlType = !segment.IsAnyRole && UiaRoles.TryGetControlType(segment.Role, out var ct) ? ct : null;
        var exact = new List<(string Key, string Value)>();
        foreach (var filter in segment.Filters)
        {
            if (filter is { Op: FilterOp.Equals, CaseInsensitive: false })
            {
                var key = UiaVocabulary.Instance.CanonicalKey(filter.Key);
                if (key is UiaVocabulary.AutomationId or UiaVocabulary.Name or UiaVocabulary.ClassName or UiaVocabulary.FrameworkId)
                {
                    exact.Add((key, filter.Value));
                }
            }
        }

        return new UiaSearchCriteria(controlType, exact);
    }
}

/// <param name="ControlType">Only elements of this type; <c>null</c> = any.</param>
/// <param name="Exact">Case-sensitive equality on <c>aid</c>, <c>name</c>, <c>class</c> or <c>fw</c>.</param>
/// <param name="WithLabels">Also read the name of every hit's <c>LabeledBy</c> label (never delegated to UIA).</param>
public sealed record UiaSearchCriteria(ControlType? ControlType, IReadOnlyList<(string Key, string Value)> Exact, bool WithLabels = false);
