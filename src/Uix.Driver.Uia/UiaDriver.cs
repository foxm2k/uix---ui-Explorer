using System.Drawing;
using FlaUI.Core.AutomationElements;
using Uix.Core.Drivers;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Uia;

/// <summary>
/// UIA driver (FlaUI). Every UIA call runs on an isolated MTA worker of the <see cref="WorkerPool{TContext}"/>
/// (CLAUDE.md invariant 3): calls on an element go to the lane of the element's process, desktop-level calls to the
/// desktop lane, so a hung application only blocks calls to itself.
/// Failures surface as <see cref="ElementStaleException"/>, <see cref="ElementAccessDeniedException"/> or
/// <see cref="TimeoutException"/> (watchdog or UIA timeout), never as raw COM errors.
/// </summary>
public sealed partial class UiaDriver : IDisposable
{
    public const string TechName = "uia";

    /// <summary>Guards against provider bugs that report cyclic parents.</summary>
    private const int MaxDepth = 256;

    /// <summary>Budget of the responsiveness probe (<c>WM_NULL</c>) before a top-level window is searched.</summary>
    public static readonly TimeSpan WindowProbeTimeout = TimeSpan.FromMilliseconds(250);

    private readonly UiaDriverOptions _options;
    private readonly WorkerPool<UiaContext> _pool;

    public UiaDriver(UiaDriverOptions? options = null)
    {
        _options = options ?? UiaDriverOptions.Default;
        _pool = new WorkerPool<UiaContext>(
            () => new UiaContext(_options),
            "Uix.UiaWorker",
            new WorkerPoolOptions(
                new WorkerDispatcherOptions(_options.DispatcherTimeout, _options.MaxStuckWorkersPerLane),
                _options.MaxProcessLanes,
                _options.LaneIdleTimeout,
                CleanupInterval: _options.LaneIdleTimeout is { } idle && idle > TimeSpan.Zero
                    ? TimeSpan.FromMilliseconds(Math.Max(1000, idle.TotalMilliseconds / 4))
                    : TimeSpan.FromSeconds(15)),
            keepAlive: ctx => ctx.HasWatchHandlers);
        _pool.WorkerAbandoned += name => WorkerAbandoned?.Invoke(name);
    }

    /// <summary>Raised when a UIA worker had to be abandoned because a call hung.</summary>
    public event Action<string>? WorkerAbandoned;

    /// <summary>Workers currently stuck in a hung call, over all lanes (for diagnostics/tests).</summary>
    public int AbandonedWorkers => _pool.AbandonedWorkers;

    /// <summary>The worker pool (lane count, idle cleanup; for tests).</summary>
    internal WorkerPool<UiaContext> Workers => _pool;

    /// <summary>Open per-process worker lanes (diagnostics).</summary>
    public int ProcessLaneCount => _pool.ProcessLaneCount;

    /// <summary>Raised with the lane name when an idle worker lane is closed.</summary>
    public event Action<string>? LaneClosed
    {
        add => _pool.LaneClosed += value;
        remove => _pool.LaneClosed -= value;
    }

    /// <summary>The automation backend in use (<c>uia3</c> or <c>uia2</c>).</summary>
    public UiaAutomationKind Automation => _options.Automation;

    /// <summary>
    /// Control-View element under the given physical screen point, or <c>null</c> if there is none or it belongs to an
    /// excluded process. UIA hit-testing returns the deepest raw element (e.g. the TextBlock inside a WPF button
    /// template); it is normalised to its nearest Control-View ancestor so the picker matches the default tree view.
    /// </summary>
    public Task<LocatedElement?> ElementFromPointAsync(int x, int y, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(LaneAt(x, y), ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                var element = ctx.Automation.FromPoint(new Point(x, y));
                element = element is null ? null : PromoteContentElement(ctx, NormalizeToControlView(ctx, element));
                if (element is null)
                {
                    return null;
                }

                var located = Describe(ctx, element);
                return IsExcluded(located) ? null : located;
            }
        }, timeout, cancellationToken);

    /// <summary>
    /// The element with the keyboard focus (recorder, S27), read on the lane of the process that owns the focus window (an embedded
    /// child process, not its host, so a hung child never blocks the host's lane; probe P-R1: focus and <c>IsPassword</c> are ready a
    /// few milliseconds after the input), normalised to the Control View; <c>null</c> if nothing has the focus or it belongs to an
    /// excluded process. The handle gets the lane of its own process (<c>Describe</c>).
    /// </summary>
    public Task<LocatedElement?> FocusedElementAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var pid = Uix.Platform.Windows.Input.ForegroundControl.FocusProcessId();
        if (pid != 0 && _options.ExcludedProcessIds.Contains(pid))
        {
            return Task.FromResult<LocatedElement?>(null);
        }

        return RunAsync(pid == 0 ? WorkerLane.Desktop : WorkerLane.ForProcess(pid), ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                var element = ctx.Automation.FocusedElement();
                element = element is null ? null : NormalizeToControlView(ctx, element);
                if (element is null)
                {
                    return null;
                }

                var located = Describe(ctx, element);
                return IsExcluded(located) ? null : located;
            }
        }, timeout, cancellationToken);
    }

    /// <summary>
    /// The Control-View element of a window handle (<c>ElementFromHandle</c> on the lane of the window's process; a raw-only
    /// element is normalised to its nearest control-view ancestor), or <c>null</c> if the window is gone or belongs to an
    /// excluded process. S14: the attach point of a foreign
    /// driver's entry root (SPEC-PHASE3 §3.4).
    /// </summary>
    public async Task<LocatedElement?> ElementFromHandleAsync(nint windowHandle, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var pid = WindowProbe.ProcessIdOf(windowHandle);
        if (windowHandle == 0 || pid == 0 || _options.ExcludedProcessIds.Contains(pid))
        {
            return null;
        }

        try
        {
            return await RunAsync(WorkerLane.ForProcess(pid), ctx =>
            {
                using (ctx.ElementCache.Activate())
                {
                    // Normalised like hit tests: an attach point must be an element that control-view searches return (review S14).
                    var element = ctx.Automation.FromHandle(windowHandle);
                    return element is null ? null : Describe(ctx, NormalizeToControlView(ctx, element));
                }
            }, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ElementStaleException)
        {
            return null;
        }
    }

    /// <summary>The desktop root element (identical in every view).</summary>
    public Task<LocatedElement> GetRootAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(WorkerLane.Desktop, ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                return Describe(ctx, UiaContext.Refresh(ctx.Automation.GetDesktop()));
            }
        }, timeout, cancellationToken);

    /// <summary>
    /// Children of <paramref name="element"/> in <paramref name="view"/>, fetched with one cached UIA call
    /// (CacheRequest with TreeScope Element|Children). Elements of excluded processes are left out.
    /// </summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    /// <exception cref="ElementAccessDeniedException">The element belongs to a process with higher privileges (UIPI).</exception>
    /// <param name="checkIntegrity">
    /// <c>true</c> (tree browsing): an element of a higher-integrity process raises <see cref="ElementAccessDeniedException"/>
    /// instead of returning an empty or partial list. Selector searches pass <c>false</c> and accept what UIA returns.
    /// </param>
    /// <param name="withLabels">Also read every child's <c>LabeledBy</c> name (selector searches that filter <c>labeledby</c>).</param>
    public Task<IReadOnlyList<LocatedElement>> GetChildrenAsync(
        object element, UiaTreeView view, TimeSpan? timeout = null, CancellationToken cancellationToken = default, bool checkIntegrity = true,
        bool withLabels = false)
    {
        var handle = Unwrap(element);
        return RunAsync<IReadOnlyList<LocatedElement>>(handle.Lane, ctx =>
        {
            using (ctx.ChildrenCache(view, withLabels).Activate())
            {
                var updated = UiaContext.Refresh(handle.Element);
                var props = updated.Properties;
                if (checkIntegrity && ctx.IsHigherIntegrity(props.ProcessId.ValueOrDefault) && !ctx.IsRoot(props.RuntimeId.ValueOrDefault))
                {
                    throw new ElementAccessDeniedException(UiaErrors.ElevatedHint);
                }

                var children = updated.CachedChildren ?? [];
                var result = new List<LocatedElement>(children.Length);
                foreach (var child in children)
                {
                    var located = Describe(ctx, child, withLabels);
                    if (!IsExcluded(located))
                    {
                        result.Add(located);
                    }
                }

                return result;
            }
        }, timeout, cancellationToken);
    }

    /// <summary>
    /// The top-level windows below the desktop root (Control View, z-order like UIA's desktop children) for selector
    /// searches. Unlike <see cref="GetChildrenAsync"/> on the root, no single UIA call covers all applications: the windows
    /// come from Win32, each one gets a <c>WM_NULL</c> probe and is then read on the lane of its process (in parallel).
    /// A window that does not respond, or whose lane is stuck, is returned as skipped instead of holding up the others.
    /// </summary>
    public async Task<IReadOnlyList<UiaTopLevelWindow>> GetTopLevelWindowsAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var windows = (await Task.Run(WindowProbe.TopLevelWindows, cancellationToken).ConfigureAwait(false))
            .Where(w => !_options.ExcludedProcessIds.Contains(w.ProcessId))
            .ToArray();
        var results = new UiaTopLevelWindow?[windows.Length];
        using (var throttle = new SemaphoreSlim(MaxParallelWindows))
        {
            await Task.WhenAll(windows.Select(async (window, i) =>
            {
                await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    results[i] = await DescribeTopLevelAsync(window, timeout, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    throttle.Release();
                }
            })).ConfigureAwait(false);
        }

        return results.OfType<UiaTopLevelWindow>().ToArray();
    }

    /// <summary>Top-level windows read at the same time (by <see cref="GetTopLevelWindowsAsync"/> and desktop-wide searches).</summary>
    public const int MaxParallelWindows = 8;

    private async Task<UiaTopLevelWindow?> DescribeTopLevelAsync(TopLevelWindow window, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var response = await Task.Run(() => WindowProbe.Ping(window.Handle, WindowProbeTimeout), cancellationToken).ConfigureAwait(false);
        if (response == WindowResponse.Gone)
        {
            return null;
        }

        if (response == WindowResponse.NotResponding)
        {
            return UiaTopLevelWindow.Unresponsive(window);
        }

        try
        {
            var located = await RunAsync(WorkerLane.ForProcess(window.ProcessId), ctx =>
            {
                using (ctx.ElementCache.Activate())
                {
                    var element = ctx.Automation.FromHandle(window.Handle);
                    if (element is null ||
                        (element.Properties.IsControlElement.TryGetValue(out var isControl) && !isControl))
                    {
                        return null;
                    }

                    return Describe(ctx, element);
                }
            }, timeout, cancellationToken, failFastIfBusy: true).ConfigureAwait(false);
            return located is null || IsExcluded(located) ? null : new UiaTopLevelWindow(located, null);
        }
        catch (Exception ex) when (ex is ElementStaleException or ElementAccessDeniedException)
        {
            return null; // closed meanwhile, or out of reach (UIPI): not listed, like UIA's own enumeration
        }
        catch (TimeoutException)
        {
            return UiaTopLevelWindow.Unresponsive(window);
        }
    }

    /// <summary>
    /// All Control-View descendants of <paramref name="element"/> that satisfy <paramref name="criteria"/>, in document
    /// order, with one UIA <c>FindAll(Descendants)</c> call that caches the summary properties of every hit.
    /// </summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public async Task<IReadOnlyList<LocatedElement>> FindDescendantsAsync(
        object element, UiaSearchCriteria criteria, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        (await FindDescendantTreeAsync(element, criteria, timeout, cancellationToken).ConfigureAwait(false)).Elements;

    /// <summary>
    /// Like <see cref="FindDescendantsAsync"/>, plus the nesting of the hits: <see cref="UiaFoundTree.Containers"/>[i] is the
    /// index of the nearest hit that contains hit i (-1 = none). One UIA call: a cache request over the descendants with
    /// the search condition as tree filter yields exactly the hits as a filtered tree (document order = pre-order).
    /// </summary>
    /// <param name="optional">
    /// Part of a larger search (one top-level window of a desktop-wide <c>&gt;&gt;</c>): a window that does not answer a
    /// <c>WM_NULL</c> probe, or whose process lane is stuck, fails fast with <see cref="TimeoutException"/>.
    /// </param>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public async Task<UiaFoundTree> FindDescendantTreeAsync(
        object element, UiaSearchCriteria criteria, TimeSpan? timeout = null, CancellationToken cancellationToken = default, bool optional = false)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var handle = Unwrap(element);
        if (optional && handle.WindowHandle != 0)
        {
            var response = await Task.Run(() => WindowProbe.Ping(handle.WindowHandle, WindowProbeTimeout), cancellationToken).ConfigureAwait(false);
            if (response == WindowResponse.NotResponding)
            {
                throw new TimeoutException("The window does not respond to messages (hung application); skipped.");
            }

            if (response == WindowResponse.Gone)
            {
                throw new ElementStaleException("The window was closed.");
            }
        }

        return await RunAsync(handle.Lane, ctx =>
        {
            using (ctx.SearchCache(criteria).Activate())
            {
                var root = UiaContext.Refresh(handle.Element);
                var elements = new List<LocatedElement>();
                var containers = new List<int>();
                var stack = new Stack<(AutomationElement Element, int Container)>();
                PushChildren(root, -1);
                while (stack.Count > 0)
                {
                    var (hit, container) = stack.Pop();
                    var located = Describe(ctx, hit, criteria.WithLabels);
                    var index = -1;
                    if (!IsExcluded(located))
                    {
                        index = elements.Count;
                        elements.Add(located);
                        containers.Add(container);
                    }

                    PushChildren(hit, index >= 0 ? index : container);
                }

                return new UiaFoundTree(elements, containers);

                void PushChildren(AutomationElement parent, int container)
                {
                    var children = parent.CachedChildren ?? [];
                    for (var i = children.Length - 1; i >= 0; i--)
                    {
                        stack.Push((children[i], container));
                    }
                }
            }
        }, timeout, cancellationToken, failFastIfBusy: optional).ConfigureAwait(false);
    }

    /// <summary>Path from the desktop root down to and including <paramref name="element"/> in <paramref name="view"/>.</summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    /// <param name="withLabels">Also read the <c>LabeledBy</c> names along the path (selector engine: model and generator).</param>
    public Task<IReadOnlyList<LocatedElement>> GetPathAsync(
        object element, UiaTreeView view, TimeSpan? timeout = null, CancellationToken cancellationToken = default, bool withLabels = false)
    {
        var handle = Unwrap(element);
        return RunAsync<IReadOnlyList<LocatedElement>>(handle.Lane, ctx =>
        {
            using ((withLabels ? ctx.ElementCacheWithLabels : ctx.ElementCache).Activate())
            {
                var walker = ctx.Walker(view);
                var path = new List<LocatedElement>();
                for (var current = UiaContext.Refresh(handle.Element); current is not null; current = walker.GetParent(current))
                {
                    if (path.Count >= MaxDepth)
                    {
                        throw new InvalidOperationException($"The element is nested deeper than {MaxDepth} levels (cyclic provider?).");
                    }

                    path.Add(Describe(ctx, current, withLabels));
                }

                path.Reverse();
                return path;
            }
        }, timeout, cancellationToken);
    }

    /// <summary>Fresh summary of the element (also a cheap liveness check).</summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public Task<LocatedElement> DescribeAsync(object element, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        return RunAsync(handle.Lane, ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                return Describe(ctx, UiaContext.Refresh(handle.Element));
            }
        }, timeout, cancellationToken);
    }

    /// <summary>All supported properties and control patterns, fetched with one cached UIA call.</summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public Task<UiaElementProperties> GetPropertiesAsync(object element, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        return RunAsync(handle.Lane, ctx =>
        {
            using (ctx.PropertiesCache.Activate())
            {
                var updated = UiaContext.Refresh(handle.Element);
                var framework = updated.FrameworkAutomationElement;
                var properties = new List<UiaProperty>(ctx.Catalog.Properties.Count);
                foreach (var entry in ctx.Catalog.Properties)
                {
                    if (TryRead(framework, entry.Id, out var value) && PropertyCatalog.Format(entry, value) is { } property)
                    {
                        properties.Add(property);
                    }
                }

                var patterns = new List<string>();
                foreach (var pattern in ctx.Catalog.Patterns)
                {
                    if (TryRead(framework, pattern.AvailabilityProperty!, out var available) && available is true)
                    {
                        patterns.Add(pattern.Name);
                    }
                }

                return new UiaElementProperties(properties, patterns);
            }
        }, timeout, cancellationToken);
    }

    public void Dispose() => _pool.Dispose();

    private static bool TryRead(FlaUI.Core.FrameworkAutomationElementBase element, FlaUI.Core.Identifiers.PropertyId id, out object? value)
    {
        try
        {
            return element.TryGetPropertyValue(id, out value);
        }
        catch (Exception ex) when (UiaErrors.Translate(ex) is not ElementStaleException)
        {
            // A single unreadable property must not hide all others.
            value = null;
            return false;
        }
    }

    private static UiaElementHandle Unwrap(object element) =>
        element as UiaElementHandle ?? throw new ArgumentException($"Not a UIA element: {element?.GetType().Name ?? "null"}.", nameof(element));

    /// <summary>Lane of the process whose window is under the point (a routing hint; the daemon's own windows → desktop).</summary>
    private static WorkerLane LaneAt(int x, int y)
    {
        var pid = WindowProbe.ProcessIdAt(x, y);
        return pid == Environment.ProcessId ? WorkerLane.Desktop : WorkerLane.ForProcess(pid);
    }

    /// <summary>
    /// A text/image without AutomationId inside a clickable control is the control's content (e.g. the TextBlock
    /// of a WPF button): the user means the control. Must be called inside an active cache scope.
    /// </summary>
    private static AutomationElement PromoteContentElement(UiaContext ctx, AutomationElement element)
    {
        var role = UiaRoles.FromControlType(element.Properties.ControlType.ValueOrDefault);
        if (role is not ("text" or "image") || !string.IsNullOrEmpty(element.Properties.AutomationId.ValueOrDefault))
        {
            return element;
        }

        var parent = ctx.ControlViewWalker.GetParent(element);
        return parent is not null && UiaRoles.IsContentHost(UiaRoles.FromControlType(parent.Properties.ControlType.ValueOrDefault))
            ? parent
            : element;
    }

    /// <summary>Must be called inside an active <see cref="UiaContext.ElementCache"/> scope.</summary>
    private static AutomationElement NormalizeToControlView(UiaContext ctx, AutomationElement element)
    {
        // "Not supported" means the UIA default, which is TRUE (e.g. MSAA-proxied WinForms buttons). Reading it with
        // ValueOrDefault would yield false and wrongly jump to the parent window.
        if (!element.Properties.IsControlElement.TryGetValue(out var isControl) || isControl)
        {
            return element;
        }

        // The Control-View walker's parent is the nearest ancestor that is a control element.
        return ctx.ControlViewWalker.GetParent(element) ?? element;
    }

    /// <summary>
    /// Name of the element's <c>LabeledBy</c> label. The reference comes from the active cache; the label itself is not
    /// part of it, so its name is read live: one extra round trip per labelled element. A vanished label counts as none.
    /// </summary>
    private static string? ReadLabel(AutomationElement element)
    {
        try
        {
            if (!element.Properties.LabeledBy.TryGetValue(out var label) || label is null)
            {
                return null;
            }

            using var live = FlaUI.Core.CacheRequest.ForceNoCache();
            return NullIfEmpty(label.Properties.Name.ValueOrDefault);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // not supported or gone: like an absent label
        }
    }

    /// <summary>Must be called inside an active cache scope that contains the summary properties (and LabeledBy if <paramref name="withLabels"/>).</summary>
    private static LocatedElement Describe(UiaContext ctx, AutomationElement element, bool withLabels = false)
    {
        var props = element.Properties;
        var pid = props.ProcessId.ValueOrDefault;
        var bounds = props.BoundingRectangle.ValueOrDefault;
        var info = new UiaElementInfo(
            Role: UiaRoles.FromControlType(props.ControlType.ValueOrDefault),
            Name: NullIfEmpty(props.Name.ValueOrDefault),
            AutomationId: NullIfEmpty(props.AutomationId.ValueOrDefault),
            ClassName: NullIfEmpty(props.ClassName.ValueOrDefault),
            FrameworkId: NullIfEmpty(props.FrameworkId.ValueOrDefault),
            ProcessId: pid,
            ProcessName: ctx.GetProcessName(pid),
            Bounds: bounds.IsEmpty ? null : new ScreenRect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
            IsOffscreen: props.IsOffscreen.ValueOrDefault,
            LabeledBy: withLabels ? ReadLabel(element) : null);

        var runtimeId = props.RuntimeId.ValueOrDefault;
        var identity = runtimeId is { Length: > 0 }
            ? $"{TechName}:{string.Join('.', runtimeId)}"
            : $"{TechName}:noid:{pid}:{info.Role}:{info.AutomationId}:{info.Name}:{bounds}";

        // Calls on the element go to the lane of its process; the desktop root (owned by csrss) to the desktop lane.
        var lane = ctx.IsRoot(runtimeId) ? WorkerLane.Desktop : WorkerLane.ForProcess(pid);
        var hwnd = props.NativeWindowHandle.ValueOrDefault;
        return new LocatedElement(info, identity, new UiaElementHandle(element, lane, hwnd));
    }

    private bool IsExcluded(LocatedElement element) => _options.ExcludedProcessIds.Contains(element.Info.ProcessId);

    /// <summary>Runs on the lane's UIA worker and translates UIA/COM failures (stale, access denied, UIA timeout).</summary>
    private Task<T> RunAsync<T>(
        WorkerLane lane, Func<UiaContext, T> work, TimeSpan? timeout, CancellationToken cancellationToken, bool failFastIfBusy = false) =>
        _pool.InvokeAsync(lane, ctx =>
        {
            try
            {
                return work(ctx);
            }
            catch (Exception ex) when (UiaErrors.Translate(ex) is { } translated)
            {
                throw translated;
            }
        }, timeout, cancellationToken, failFastIfBusy);

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
