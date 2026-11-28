using System.Drawing;
using FlaUI.Core.AutomationElements;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>
/// UIA driver (FlaUI UIA3). Every UIA call runs on the dedicated MTA worker (CLAUDE.md invariant 3).
/// </summary>
public sealed class UiaDriver : IDisposable
{
    public const string TechName = "uia";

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

    /// <summary>
    /// Control-View element under the given physical screen point, or <c>null</c> if there is none or it belongs to an
    /// excluded process. UIA hit-testing returns the deepest raw element (e.g. the TextBlock inside a WPF button
    /// template); it is normalised to its nearest Control-View ancestor so the picker matches the default tree view.
    /// </summary>
    public Task<LocatedElement?> ElementFromPointAsync(int x, int y, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        _dispatcher.InvokeAsync(ctx =>
        {
            using (ctx.ElementCache.Activate())
            {
                var element = ctx.Automation.FromPoint(new Point(x, y));
                element = element is null ? null : PromoteContentElement(ctx, NormalizeToControlView(ctx, element));
                return element is null ? null : Describe(ctx, element);
            }
        }, timeout, cancellationToken);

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
        if (element.Properties.IsControlElement.ValueOrDefault)
        {
            return element;
        }

        // The Control-View walker's parent is the nearest ancestor that is a control element.
        return ctx.ControlViewWalker.GetParent(element) ?? element;
    }

    public void Dispose() => _dispatcher.Dispose();

    /// <summary>Must be called inside an active <see cref="UiaContext.ElementCache"/> scope.</summary>
    private LocatedElement? Describe(UiaContext ctx, AutomationElement element)
    {
        var props = element.Properties;
        var pid = props.ProcessId.ValueOrDefault;
        if (_options.ExcludedProcessIds.Contains(pid))
        {
            return null;
        }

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

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
