using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA2;
using FlaUI.UIA3;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>Per-worker UIA state. Lives and is used only on its worker thread.</summary>
internal sealed class UiaContext : IDisposable
{
    private const int MaxCachedProcesses = 512;

    private readonly Dictionary<int, ProcessFacts> _processes = [];
    private readonly Dictionary<(UiaTreeView View, bool WithLabels), CacheRequest> _childrenCaches = [];
    private CacheRequest? _elementCacheWithLabels;
    private CacheRequest? _actionCache;
    private CacheRequest? _runtimeIdCache;
    private CacheRequest? _windowHandleCache;
    private CacheRequest? _snapshotChildrenProbe;
    private readonly Dictionary<TreeScope, CacheRequest> _snapshotCaches = [];
    private readonly Dictionary<UiaTreeView, ITreeWalker> _walkers = [];
    private int[]? _rootRuntimeId;
    private int _watchHandlers;
    private int _disposed;

    public UiaContext(UiaDriverOptions options)
    {
        // UIA2 (managed System.Windows.Automation) has no connection/transaction timeouts; the watchdog bounds its calls.
        Automation = options.Automation == UiaAutomationKind.Uia2
            ? new UIA2Automation()
            : new UIA3Automation { ConnectionTimeout = options.ConnectionTimeout, TransactionTimeout = options.TransactionTimeout };

        var props = Automation.PropertyLibrary.Element;
        SummaryProperties =
        [
            props.ControlType, props.Name, props.AutomationId, props.ClassName, props.FrameworkId,
            props.ProcessId, props.BoundingRectangle, props.IsOffscreen, props.RuntimeId, props.IsControlElement,
            props.NativeWindowHandle,
        ];
        ElementCache = CreateCache(TreeScope.Element, TrueCondition.Default);
        Catalog = PropertyCatalog.Create(Automation);
        PropertiesCache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
        foreach (var entry in Catalog.Properties)
        {
            PropertiesCache.Add(entry.Id);
        }

        foreach (var pattern in Catalog.Patterns)
        {
            PropertiesCache.Add(pattern.AvailabilityProperty!);
        }
    }

    /// <summary>UIA3 (COM) or UIA2 (managed) automation; the driver uses only the common FlaUI abstraction.</summary>
    public AutomationBase Automation { get; }

    /// <summary>The properties a <c>NodeSummary</c> needs.</summary>
    public IReadOnlyList<PropertyId> SummaryProperties { get; }

    /// <summary>Summary properties of one element in one cross-process round trip.</summary>
    public CacheRequest ElementCache { get; }

    /// <summary>All known element and pattern properties plus pattern availability (for <c>element.properties</c>).</summary>
    public CacheRequest PropertiesCache { get; }

    public PropertyCatalog Catalog { get; }

    /// <summary>Everything an action needs to know about one element, in one round trip (SPEC-PHASE4 §6.1).</summary>
    public CacheRequest ActionCache => _actionCache ??= CreateActionCache();

    /// <summary>Only the RuntimeId, for walking up from a hit-tested element.</summary>
    public CacheRequest RuntimeIdCache => _runtimeIdCache ??= CreateSingle(Automation.PropertyLibrary.Element.RuntimeId);

    /// <summary>Only the NativeWindowHandle, for finding an element's nearest window.</summary>
    public CacheRequest WindowHandleCache => _windowHandleCache ??= CreateSingle(Automation.PropertyLibrary.Element.NativeWindowHandle);

    /// <summary>Walks the Control View (the default tree view, SPEC §6.3).</summary>
    public ITreeWalker ControlViewWalker => Walker(UiaTreeView.Control);

    public ITreeWalker Walker(UiaTreeView view)
    {
        if (!_walkers.TryGetValue(view, out var walker))
        {
            var factory = Automation.TreeWalkerFactory;
            walker = view switch
            {
                UiaTreeView.Raw => factory.GetRawViewWalker(),
                UiaTreeView.Content => factory.GetContentViewWalker(),
                _ => factory.GetControlViewWalker(),
            };
            _walkers[view] = walker;
        }

        return walker;
    }

    /// <summary>
    /// Caches the element plus its children <b>in the given view</b> with all summary properties: one round trip for the
    /// whole child list instead of several per child (SPEC §8: <c>tree.children</c> ≤ 200 ms for ≤ 500 children).
    /// The tree filter gives view semantics like the walker (non-matching raw nodes are skipped, their matching
    /// descendants are lifted), unlike <c>FindAll(Children, condition)</c>.
    /// </summary>
    public CacheRequest ChildrenCache(UiaTreeView view, bool withLabels = false)
    {
        if (!_childrenCaches.TryGetValue((view, withLabels), out var cache))
        {
            var props = Automation.PropertyLibrary.Element;
            ConditionBase filter = view switch
            {
                UiaTreeView.Raw => TrueCondition.Default,
                UiaTreeView.Content => new PropertyCondition(props.IsContentElement, true),
                _ => new PropertyCondition(props.IsControlElement, true),
            };
            cache = CreateCache(TreeScope.Element | TreeScope.Children, filter, withLabels);
            _childrenCaches[(view, withLabels)] = cache;
        }

        return cache;
    }

    /// <summary>
    /// Cache request of a <c>&gt;&gt;</c> search: the element plus all its descendants, filtered by <see cref="ConditionFor"/>,
    /// with the summary properties. The cached children of each node are then its nearest matching descendants, which gives
    /// the hits in document order (pre-order) together with their nesting, in one round trip like <c>FindAll</c>.
    /// </summary>
    public CacheRequest SearchCache(UiaSearchCriteria criteria) =>
        CreateCache(TreeScope.Element | TreeScope.Descendants, ConditionFor(criteria), criteria.WithLabels);

    /// <summary>
    /// Cache request of <c>page.snapshot</c> (S26): the Control View of <paramref name="scope"/> with the summary properties, the
    /// <c>LabeledBy</c> reference and the states a snapshot line shows (enabled, focus, password, toggle, selection, expand/collapse,
    /// value pattern and its read-only flag). Never the value itself: values are read live, and only for non-password fields.
    /// </summary>
    public CacheRequest SnapshotCache(TreeScope scope)
    {
        if (!_snapshotCaches.TryGetValue(scope, out var cache))
        {
            var library = Automation.PropertyLibrary;
            cache = CreateCache(scope, new PropertyCondition(library.Element.IsControlElement, true), withLabels: true);
            PropertyId[] ids =
            [
                library.Element.IsEnabled, library.Element.HasKeyboardFocus, library.Element.IsPassword,
                library.PatternAvailability.IsValuePatternAvailable, library.Value.IsReadOnly,
                library.PatternAvailability.IsTogglePatternAvailable, library.Toggle.ToggleState,
                library.PatternAvailability.IsSelectionItemPatternAvailable, library.SelectionItem.IsSelected,
                library.PatternAvailability.IsExpandCollapsePatternAvailable, library.ExpandCollapse.ExpandCollapseState,
            ];
            foreach (var id in ids.Where(id => id != PropertyId.NotSupportedByFramework))
            {
                cache.Add(id);
            }

            _snapshotCaches[scope] = cache;
        }

        return cache;
    }

    /// <summary>
    /// The Control-View children of an element with nothing but <c>IsOffscreen</c> (S26 hardening): the cheap first step of a pruned
    /// snapshot walk. The provider still enumerates every child, but computes none of the ~20 other properties for children whose
    /// subtree the snapshot drops anyway (offscreen); full properties are read only for the children that stay.
    /// </summary>
    public CacheRequest SnapshotChildrenProbe => _snapshotChildrenProbe ??= CreateChildrenProbe();

    private CacheRequest CreateChildrenProbe()
    {
        var props = Automation.PropertyLibrary.Element;
        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Children,
            TreeFilter = new PropertyCondition(props.IsControlElement, true),
            AutomationElementMode = AutomationElementMode.Full,
        };
        cache.Add(props.IsOffscreen);
        return cache;
    }

    /// <summary><see cref="ElementCache"/> plus the <c>LabeledBy</c> reference (its name is read live, see <c>UiaDriver.ReadLabel</c>).</summary>
    public CacheRequest ElementCacheWithLabels => _elementCacheWithLabels ??= CreateCache(TreeScope.Element, TrueCondition.Default, withLabels: true);

    /// <summary>
    /// UIA condition of a selector search: always <c>IsControlElement</c> (Control View, like the tree), plus the
    /// ControlType and the case-sensitive exact properties of <paramref name="criteria"/>.
    /// </summary>
    public ConditionBase ConditionFor(UiaSearchCriteria criteria)
    {
        var cf = Automation.ConditionFactory;
        var conditions = new List<ConditionBase> { new PropertyCondition(Automation.PropertyLibrary.Element.IsControlElement, true) };
        if (criteria.ControlType is { } controlType)
        {
            conditions.Add(cf.ByControlType(controlType));
        }

        foreach (var (key, value) in criteria.Exact)
        {
            conditions.Add(key switch
            {
                UiaVocabulary.AutomationId => cf.ByAutomationId(value),
                UiaVocabulary.Name => cf.ByName(value),
                UiaVocabulary.ClassName => cf.ByClassName(value),
                UiaVocabulary.FrameworkId => cf.ByFrameworkId(value),
                _ => throw new ArgumentException($"'{key}' cannot be delegated to UIA.", nameof(criteria)),
            });
        }

        return conditions.Count == 1 ? conditions[0] : new AndCondition([.. conditions]);
    }

    /// <summary>RuntimeId of the desktop root (resolved once per worker).</summary>
    public bool IsRoot(int[]? runtimeId)
    {
        if (runtimeId is not { Length: > 0 })
        {
            return false;
        }

        if (_rootRuntimeId is null)
        {
            using (ElementCache.Activate())
            {
                _rootRuntimeId = Refresh(Automation.GetDesktop()).Properties.RuntimeId.ValueOrDefault ?? [];
            }
        }

        return runtimeId.AsSpan().SequenceEqual(_rootRuntimeId);
    }

    /// <summary>
    /// Re-reads the element with the active cache request (one round trip). Also the liveness check: throws if the
    /// element no longer exists.
    /// </summary>
    public static AutomationElement Refresh(AutomationElement element) =>
        element.FrameworkAutomationElement.GetUpdatedCache()
        ?? throw new ElementStaleException("The element is no longer available (it was closed or removed).");

    public string? GetProcessName(int pid) => GetProcess(pid).Name;

    /// <summary>True if UIPI blocks this process from automating <paramref name="pid"/>.</summary>
    public bool IsHigherIntegrity(int pid) => GetProcess(pid).HigherIntegrity;

    /// <summary>Elements with registered watch handlers on this automation instance (keeps the lane alive, S24).</summary>
    public bool HasWatchHandlers => Volatile.Read(ref _watchHandlers) > 0;

    /// <summary>Set when the worker's context is disposed (its event handlers end with it).</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void AddWatchHandlers(int delta) => Interlocked.Add(ref _watchHandlers, delta);

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        Automation.Dispose();
    }

    private ProcessFacts GetProcess(int pid)
    {
        if (!_processes.TryGetValue(pid, out var facts))
        {
            facts = new ProcessFacts(ProcessImage.TryGetImageName(pid), ProcessIntegrity.IsHigherThanCurrent(pid));
            if (_processes.Count >= MaxCachedProcesses)
            {
                _processes.Clear();
            }

            _processes[pid] = facts;
        }

        return facts;
    }

    private CacheRequest CreateCache(TreeScope scope, ConditionBase filter, bool withLabels = false)
    {
        var cache = new CacheRequest { TreeScope = scope, TreeFilter = filter, AutomationElementMode = AutomationElementMode.Full };
        foreach (var property in SummaryProperties)
        {
            cache.Add(property);
        }

        if (withLabels)
        {
            cache.Add(Automation.PropertyLibrary.Element.LabeledBy);
        }

        return cache;
    }

    private CacheRequest CreateActionCache()
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        var library = Automation.PropertyLibrary;
        var element = library.Element;
        var availability = library.PatternAvailability;
        PropertyId[] ids =
        [
            element.IsEnabled, element.IsOffscreen, element.BoundingRectangle, element.IsKeyboardFocusable, element.HasKeyboardFocus,
            element.IsPassword, element.FrameworkId, element.NativeWindowHandle, element.ProcessId, element.ControlType, element.RuntimeId,
            availability.IsInvokePatternAvailable, availability.IsTogglePatternAvailable, availability.IsSelectionItemPatternAvailable,
            availability.IsExpandCollapsePatternAvailable, availability.IsLegacyIAccessiblePatternAvailable, availability.IsValuePatternAvailable,
            availability.IsSelectionPatternAvailable, availability.IsScrollItemPatternAvailable, availability.IsItemContainerPatternAvailable,
            library.Value.IsReadOnly, library.LegacyIAccessible.DefaultAction, library.ExpandCollapse.ExpandCollapseState,
        ];
        foreach (var id in ids.Where(id => id != PropertyId.NotSupportedByFramework))
        {
            cache.Add(id);
        }

        return cache;
    }

    private static CacheRequest CreateSingle(PropertyId id)
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cache.Add(id);
        return cache;
    }

    private sealed record ProcessFacts(string? Name, bool HigherIntegrity);
}
