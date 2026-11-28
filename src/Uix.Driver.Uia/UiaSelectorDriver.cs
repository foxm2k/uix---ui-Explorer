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

    public string? GetAttribute(string key) => key switch
    {
        UiaVocabulary.AutomationId => Element.Info.AutomationId,
        UiaVocabulary.Name => Element.Info.Name,
        UiaVocabulary.ClassName => Element.Info.ClassName,
        UiaVocabulary.FrameworkId => Element.Info.FrameworkId,
        UiaVocabulary.Process => Element.Info.ProcessName,
        _ => null,
    };
}

/// <summary>UIA vocabulary v1 (SPEC §5.2): roles = lower-case ControlType names, keys <c>aid, name, class, fw, process</c>.</summary>
public static partial class UiaVocabulary
{
    public const string AutomationId = "aid";
    public const string Name = "name";
    public const string ClassName = "class";
    public const string FrameworkId = "fw";
    public const string Process = "process";

    public static DriverVocabulary Instance { get; } = new(
        Enum.GetValues<ControlType>().Select(UiaRoles.FromControlType),
        [AutomationId, Name, ClassName, FrameworkId, Process],
        caseInsensitive: true);

    /// <summary>Process of every UWP frame window (the app content runs in its own process below it).</summary>
    public const string UwpFrameHost = "ApplicationFrameHost.exe";

    /// <summary>
    /// Generator rules (SPEC §5.5): target keys <c>aid → name → class</c>; anchor = top-level window with <c>process</c>
    /// plus <c>aid</c> or <c>class</c> (else <c>name</c>). UWP: the top-level window belongs to ApplicationFrameHost.exe,
    /// so the anchor is the app's content window below it (first window of another process); the frame keeps only its
    /// <c>class</c>.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = [AutomationId, Name, ClassName],
        AnchorBaseKeys = [Process],
        AnchorKeys = [AutomationId, ClassName, Name],
        FrameKeys = [ClassName],
        FindAnchor = FindUwpAnchor,
        IsVolatile = IsVolatileValue,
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
/// <c>&gt;</c> uses the cached control-view children, <c>&gt;&gt;</c> one UIA <c>FindAll(Descendants)</c> whose condition carries
/// <c>IsControlElement</c>, the role's ControlType and every case-sensitive <c>=</c> filter on <c>aid/name/class/fw</c>
/// (SPEC §5.5: exact filters are delegated). Everything else is checked by the engine.
/// <para>
/// Keeping the UIA worker responsive: a <c>&gt;&gt;</c> search from the desktop is split into one search per top-level window
/// (the cancellation token is checked between them), so no single UIA call has to cover the whole desktop. A context that
/// times out (hung application) is skipped and reported in <see cref="FindResult.Skipped"/> instead of failing the selector;
/// vanished and UIPI-protected contexts simply have no candidates.
/// </para>
/// </summary>
public sealed class UiaSelectorDriver(UiaDriver driver, TimeSpan? callTimeout = null) : IDriver
{
    private string? _rootIdentity;

    public string Tech => UiaDriver.TechName;

    public DriverVocabulary Vocabulary => UiaVocabulary.Instance;

    public GeneratorProfile Generation => UiaVocabulary.Generation;

    public async ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        var uia = node as UiaNode ?? throw new ArgumentException($"Not a UIA node: {node?.GetType().Name ?? "null"}.", nameof(node));
        var path = await driver.GetPathAsync(uia.Element.NativeElement, UiaTreeView.Control, callTimeout, cancellationToken).ConfigureAwait(false);
        return path.Select(e => (INode)new UiaNode(e)).ToArray();
    }

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, Tech);

    public async ValueTask<INode> GetRootAsync(CancellationToken cancellationToken)
    {
        var root = new UiaNode(await driver.GetRootAsync(callTimeout, cancellationToken).ConfigureAwait(false));
        _rootIdentity = root.Identity;
        return root;
    }

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(segment);
        var node = context as UiaNode ?? throw new ArgumentException($"Not a UIA node: {context.GetType().Name}.", nameof(context));
        var skipped = new List<string>();
        var candidates = new List<INode>();

        if (combinator == Combinator.Child)
        {
            candidates.AddRange(await SearchAsync(node.Element, () => driver.GetChildrenAsync(
                node.Element.NativeElement, UiaTreeView.Control, callTimeout, cancellationToken, checkIntegrity: false), skipped).ConfigureAwait(false));
            return new FindResult(candidates, skipped);
        }

        var criteria = CriteriaFor(segment);
        if (node.Identity != _rootIdentity)
        {
            candidates.AddRange(await SearchAsync(node.Element, () => driver.FindDescendantsAsync(
                node.Element.NativeElement, criteria, callTimeout, cancellationToken), skipped).ConfigureAwait(false));
            return new FindResult(candidates, skipped);
        }

        // Desktop: each top-level window (a candidate itself, the engine filters it) followed by its descendants = document order.
        var windows = await SearchAsync(node.Element, () => driver.GetChildrenAsync(
            node.Element.NativeElement, UiaTreeView.Control, callTimeout, cancellationToken, checkIntegrity: false), skipped).ConfigureAwait(false);
        foreach (var window in windows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidates.Add(window);
            candidates.AddRange(await SearchAsync(window.Element, () => driver.FindDescendantsAsync(
                window.Element.NativeElement, criteria, callTimeout, cancellationToken), skipped).ConfigureAwait(false));
        }

        return new FindResult(candidates, skipped);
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
public sealed record UiaSearchCriteria(ControlType? ControlType, IReadOnlyList<(string Key, string Value)> Exact);
