using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>
/// UIA driver (FlaUI UIA3). Every UIA call runs on the dedicated MTA worker (CLAUDE.md invariant 3).
/// Failures surface as <see cref="ElementStaleException"/>, <see cref="ElementAccessDeniedException"/> or
/// <see cref="TimeoutException"/> (watchdog or UIA timeout), never as raw COM errors.
/// </summary>
public sealed class UiaDriver : IDisposable
{
    public const string TechName = "uia";

    /// <summary>Guards against provider bugs that report cyclic parents.</summary>
    private const int MaxDepth = 256;

    private readonly UiaDriverOptions _options;
    private readonly WorkerDispatcher<UiaContext> _dispatcher;

    public UiaDriver(UiaDriverOptions? options = null)
    {
        _options = options ?? UiaDriverOptions.Default;
        _dispatcher = new WorkerDispatcher<UiaContext>(
            () => new UiaContext(_options),
            "Uix.UiaWorker",
            ApartmentState.MTA,
            new WorkerDispatcherOptions(_options.DispatcherTimeout));
        _dispatcher.WorkerAbandoned += name => WorkerAbandoned?.Invoke(name);
    }

    /// <summary>Raised when a UIA worker had to be abandoned because a call hung.</summary>
    public event Action<string>? WorkerAbandoned;

    /// <summary>Workers currently stuck in a hung call (for diagnostics/tests).</summary>
    public int AbandonedWorkers => _dispatcher.AbandonedWorkers;

    /// <summary>
    /// Control-View element under the given physical screen point, or <c>null</c> if there is none or it belongs to an
    /// excluded process. UIA hit-testing returns the deepest raw element (e.g. the TextBlock inside a WPF button
    /// template); it is normalised to its nearest Control-View ancestor so the picker matches the default tree view.
    /// </summary>
    public Task<LocatedElement?> ElementFromPointAsync(int x, int y, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(ctx =>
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

    /// <summary>The desktop root element (identical in every view).</summary>
    public Task<LocatedElement> GetRootAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(ctx =>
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
    public Task<IReadOnlyList<LocatedElement>> GetChildrenAsync(
        object element, UiaTreeView view, TimeSpan? timeout = null, CancellationToken cancellationToken = default, bool checkIntegrity = true)
    {
        var native = Unwrap(element);
        return RunAsync<IReadOnlyList<LocatedElement>>(ctx =>
        {
            using (ctx.ChildrenCache(view).Activate())
            {
                var updated = UiaContext.Refresh(native);
                var props = updated.Properties;
                if (checkIntegrity && ctx.IsHigherIntegrity(props.ProcessId.ValueOrDefault) && !ctx.IsRoot(props.RuntimeId.ValueOrDefault))
                {
                    throw new ElementAccessDeniedException(UiaErrors.ElevatedHint);
                }

                var children = updated.CachedChildren ?? [];
                var result = new List<LocatedElement>(children.Length);
                foreach (var child in children)
                {
                    var located = Describe(ctx, child);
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
    /// All Control-View descendants of <paramref name="element"/> that satisfy <paramref name="criteria"/>, in document
    /// order, with one UIA <c>FindAll(Descendants)</c> call that caches the summary properties of every hit.
    /// </summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public Task<IReadOnlyList<LocatedElement>> FindDescendantsAsync(
        object element, UiaSearchCriteria criteria, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var native = Unwrap(element);
        return RunAsync<IReadOnlyList<LocatedElement>>(ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                var found = native.FindAll(TreeScope.Descendants, ctx.ConditionFor(criteria));
                var result = new List<LocatedElement>(found.Length);
                foreach (var hit in found)
                {
                    var located = Describe(ctx, hit);
                    if (!IsExcluded(located))
                    {
                        result.Add(located);
                    }
                }

                return result;
            }
        }, timeout, cancellationToken);
    }

    /// <summary>Path from the desktop root down to and including <paramref name="element"/> in <paramref name="view"/>.</summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public Task<IReadOnlyList<LocatedElement>> GetPathAsync(object element, UiaTreeView view, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var native = Unwrap(element);
        return RunAsync<IReadOnlyList<LocatedElement>>(ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                var walker = ctx.Walker(view);
                var path = new List<LocatedElement>();
                for (var current = UiaContext.Refresh(native); current is not null; current = walker.GetParent(current))
                {
                    if (path.Count >= MaxDepth)
                    {
                        throw new InvalidOperationException($"The element is nested deeper than {MaxDepth} levels (cyclic provider?).");
                    }

                    path.Add(Describe(ctx, current));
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
        var native = Unwrap(element);
        return RunAsync(ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                return Describe(ctx, UiaContext.Refresh(native));
            }
        }, timeout, cancellationToken);
    }

    /// <summary>All supported properties and control patterns, fetched with one cached UIA call.</summary>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public Task<UiaElementProperties> GetPropertiesAsync(object element, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var native = Unwrap(element);
        return RunAsync(ctx =>
        {
            using (ctx.PropertiesCache.Activate())
            {
                var updated = UiaContext.Refresh(native);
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

    public void Dispose() => _dispatcher.Dispose();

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

    private static AutomationElement Unwrap(object element) =>
        element as AutomationElement ?? throw new ArgumentException($"Not a UIA element: {element?.GetType().Name ?? "null"}.", nameof(element));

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

    /// <summary>Must be called inside an active cache scope that contains the summary properties.</summary>
    private static LocatedElement Describe(UiaContext ctx, AutomationElement element)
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
            IsOffscreen: props.IsOffscreen.ValueOrDefault);

        var runtimeId = props.RuntimeId.ValueOrDefault;
        var identity = runtimeId is { Length: > 0 }
            ? $"{TechName}:{string.Join('.', runtimeId)}"
            : $"{TechName}:noid:{pid}:{info.Role}:{info.AutomationId}:{info.Name}:{bounds}";

        return new LocatedElement(info, identity, element);
    }

    private bool IsExcluded(LocatedElement element) => _options.ExcludedProcessIds.Contains(element.Info.ProcessId);

    /// <summary>Runs on the UIA worker and translates UIA/COM failures (stale, access denied, UIA timeout).</summary>
    private Task<T> RunAsync<T>(Func<UiaContext, T> work, TimeSpan? timeout, CancellationToken cancellationToken) =>
        _dispatcher.InvokeAsync(ctx =>
        {
            try
            {
                return work(ctx);
            }
            catch (Exception ex) when (UiaErrors.Translate(ex) is { } translated)
            {
                throw translated;
            }
        }, timeout, cancellationToken);

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
