using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using Uix.Core.Drivers;
using Uix.Platform.Windows.Threading;

namespace Uix.Driver.Uia;

/// <summary>
/// UIA events for <c>tree.watch</c> (SPEC-PHASE5 §3.2, ARCHITECTURE §6.6). Handlers are registered and removed on the lane of the
/// element's process (registering blocks while the target hangs, P-E1); the callbacks run on UIA's own threads and only call the
/// given action, never UIA (CLAUDE.md invariant 3). A lane with registered handlers is kept alive, because disposing its automation
/// instance silently ends them.
/// </summary>
public sealed partial class UiaDriver
{
    /// <summary>Frameworks whose providers (Win32 controls behind UIA's MSAA proxy) raise no structure or name events (P-E1): polled.</summary>
    private static readonly HashSet<string> s_pollingFrameworks = new(StringComparer.OrdinalIgnoreCase) { "Win32", "WinForm" };

    private int _watchRegistrations;

    /// <summary>Elements with registered event handlers over all lanes (diagnostics and tests, AK-E3).</summary>
    public int WatchRegistrations => Volatile.Read(ref _watchRegistrations);

    /// <summary>
    /// Prepares watching an element: its top-level window and, with <paramref name="events"/>, UIA event handlers for structure changes
    /// (<c>Element | Children</c>) and the summary properties of the element and its children. The registration is <c>null</c> where
    /// events are not available (UIA2, the desktop root, Win32/WinForms providers): the caller polls instead.
    /// </summary>
    /// <param name="onEvent">Called on a UIA thread for every event; must return at once and never call UIA.</param>
    /// <exception cref="ElementStaleException">The element no longer exists.</exception>
    public async Task<UiaWatch> WatchAsync(object element, Action onEvent, bool events, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        var handle = Unwrap(element);
        var handoff = new WatchHandoff<UiaWatchRegistration>();
        try
        {
            return await RunAsync(handle.Lane, ctx => Watch(ctx, handle, onEvent, events, handoff), timeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Timed out or cancelled while the lane was registering (a hung target): a registration that arrives later is removed.
            if (handoff.Abandon() is { } late)
            {
                _ = UnwatchAsync(late, TimeSpan.FromSeconds(2));
            }

            throw;
        }
    }

    private UiaWatch Watch(UiaContext ctx, UiaElementHandle handle, Action onEvent, bool events, WatchHandoff<UiaWatchRegistration> handoff)
    {
        nint topLevel;
        string? framework;
        int pid;
        using (ctx.ElementCache.Activate())
        {
            var updated = UiaContext.Refresh(handle.Element);
            var props = updated.Properties;
            pid = props.ProcessId.ValueOrDefault;
            if (ctx.IsRoot(props.RuntimeId.ValueOrDefault))
            {
                return new UiaWatch(0, pid, null); // the desktop: top-level windows come and go without reliable events
            }

            framework = props.FrameworkId.ValueOrDefault;
            topLevel = TopLevelWindow(ctx, updated);
        }

        if (!events || _options.Automation == UiaAutomationKind.Uia2 || (framework is not null && s_pollingFrameworks.Contains(framework)))
        {
            return new UiaWatch(topLevel, pid, null);
        }

        var registration = Register(ctx, handle, onEvent);
        if (!handoff.Deliver(registration))
        {
            // The caller gave up meanwhile: nobody would ever remove these handlers.
            if (registration.MarkReleased())
            {
                ReleaseOnLane(registration);
            }

            return new UiaWatch(topLevel, pid, null);
        }

        return new UiaWatch(topLevel, pid, registration);
    }

    /// <summary>Removes the handlers of a registration (on its lane; best effort, idempotent). Never throws for a gone element or lane.</summary>
    public async Task UnwatchAsync(UiaWatchRegistration registration, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!registration.MarkReleased())
        {
            return;
        }

        try
        {
            // Handlers of a disposed automation instance are gone already (P-E1).
            if (registration.IsAlive)
            {
                await _pool.InvokeAsync(registration.Lane, _ =>
                {
                    Unregister(registration);
                    return 0;
                }, timeout, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            // A hung target: the watchdog abandons its worker; a closed pool: the handlers ended with their automation.
        }
        finally
        {
            Released(registration);
        }
    }

    /// <summary>On the registration's lane: removes its handlers right away and updates the counters.</summary>
    private void ReleaseOnLane(UiaWatchRegistration registration)
    {
        try
        {
            if (registration.IsAlive)
            {
                Unregister(registration);
            }
        }
        finally
        {
            Released(registration);
        }
    }

    private static void Unregister(UiaWatchRegistration registration)
    {
        var framework = registration.Element.FrameworkAutomationElement;
        TryUnregister(() => framework.UnregisterStructureChangedEventHandler(registration.Structure));
        if (registration.Property is { } property)
        {
            TryUnregister(() => framework.UnregisterPropertyChangedEventHandler(property));
        }
    }

    private void Released(UiaWatchRegistration registration)
    {
        registration.Owner?.AddWatchHandlers(-1);
        Interlocked.Decrement(ref _watchRegistrations);
    }

    private UiaWatchRegistration Register(UiaContext ctx, UiaElementHandle handle, Action onEvent)
    {
        var element = handle.Element;
        var automation = element.Automation;
        var props = automation.PropertyLibrary.Element;
        void Raise()
        {
            try
            {
                onEvent();
            }
            catch (Exception)
            {
                // never let a failure travel into UIA's thread
            }
        }

        var structure = element.RegisterStructureChangedEvent(TreeScope.Element | TreeScope.Children, (_, _, _) => Raise());
        PropertyChangedEventHandlerBase? property;
        try
        {
            property = element.RegisterPropertyChangedEvent(
                TreeScope.Element | TreeScope.Children, (_, _, _) => Raise(), props.Name, props.BoundingRectangle, props.IsOffscreen, props.IsEnabled);
        }
        catch
        {
            TryUnregister(() => element.FrameworkAutomationElement.UnregisterStructureChangedEventHandler(structure));
            throw;
        }

        // The handlers live as long as the automation instance they were registered with. Usually that is the lane's (kept alive while
        // handlers exist); an element from an earlier lane keeps its old, already disposed automation, whose later handlers stay.
        var owner = ReferenceEquals(automation, ctx.Automation) ? ctx : null;
        owner?.AddWatchHandlers(1);
        Interlocked.Increment(ref _watchRegistrations);
        return new UiaWatchRegistration(element, handle.Lane, structure, property, owner);
    }

    /// <summary>The <c>NativeWindowHandle</c> of the element's top-level window (the ancestor below the desktop), 0 if unknown.</summary>
    private static nint TopLevelWindow(UiaContext ctx, AutomationElement element)
    {
        var walker = ctx.Walker(UiaTreeView.Raw);
        var current = element;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            var parent = walker.GetParent(current);
            if (parent is null || ctx.IsRoot(parent.Properties.RuntimeId.ValueOrDefault))
            {
                return current.Properties.NativeWindowHandle.ValueOrDefault;
            }

            current = parent;
        }

        return 0;
    }

    private static void TryUnregister(Action unregister)
    {
        try
        {
            unregister();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // element gone or provider unreachable: the handler goes with it
        }
    }
}

/// <param name="TopLevelWindow">The element's top-level window (debouncing and storm protection per window), 0 = unknown or the desktop.</param>
/// <param name="Registration">The event handlers; <c>null</c> = no events, poll instead.</param>
public sealed record UiaWatch(nint TopLevelWindow, int ProcessId, UiaWatchRegistration? Registration);

/// <summary>Registered UIA event handlers of one watched element (<see cref="UiaDriver.WatchAsync"/>).</summary>
public sealed class UiaWatchRegistration
{
    private int _released;

    internal UiaWatchRegistration(
        AutomationElement element, WorkerLane lane, StructureChangedEventHandlerBase structure, PropertyChangedEventHandlerBase? property, UiaContext? owner)
    {
        Element = element;
        Lane = lane;
        Structure = structure;
        Property = property;
        Owner = owner;
    }

    internal AutomationElement Element { get; }

    internal WorkerLane Lane { get; }

    internal StructureChangedEventHandlerBase Structure { get; }

    internal PropertyChangedEventHandlerBase? Property { get; }

    internal UiaContext? Owner { get; }

    /// <summary>False once the automation instance of the handlers was disposed (e.g. its worker was abandoned after a hang).</summary>
    public bool IsAlive => Owner is not { IsDisposed: true } && Volatile.Read(ref _released) == 0;

    internal bool MarkReleased() => Interlocked.Exchange(ref _released, 1) == 0;
}

/// <summary>
/// Hands a result from a lane job to its caller exactly once (S24): either the caller gets it, or (it gave up first) the lane keeps it
/// and cleans it up, or (both raced) the caller cleans it up after its failure. Used for UIA event registrations that may finish after
/// the caller's budget (registering blocks while the target hangs).
/// </summary>
internal sealed class WatchHandoff<T>
    where T : class
{
    private const int Open = 0;
    private const int Delivered = 1;
    private const int Abandoned = 2;
    private int _state;
    private T? _value;

    /// <summary>On the lane; <c>false</c> if the caller already gave up (the lane must clean up <paramref name="value"/>).</summary>
    public bool Deliver(T value)
    {
        Volatile.Write(ref _value, value);
        return Interlocked.CompareExchange(ref _state, Delivered, Open) == Open;
    }

    /// <summary>The caller failed: the delivered value it will never see (to clean up), or <c>null</c> if the lane has not delivered.</summary>
    public T? Abandon() => Interlocked.CompareExchange(ref _state, Abandoned, Open) == Delivered ? Volatile.Read(ref _value) : null;
}
