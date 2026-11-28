using Uix.Daemon.Picker;
using Uix.Driver.Uia;
using Uix.Protocol.Dtos;

namespace Uix.Daemon.Windows;

/// <summary>Element lookup via the UIA driver; registers results so they get an <c>elementId</c>.</summary>
public sealed class UiaElementLocator(UiaDriver driver, ElementRegistry registry, TimeSpan? lookupTimeout = null) : IElementLocator
{
    private readonly TimeSpan _timeout = lookupTimeout ?? TimeSpan.FromSeconds(3);

    public async Task<LocatedNode?> FromPointAsync(int x, int y, CancellationToken cancellationToken)
    {
        var located = await driver.ElementFromPointAsync(x, y, _timeout, cancellationToken).ConfigureAwait(false);
        if (located is null)
        {
            return null;
        }

        var id = registry.Register(located.IdentityKey, located.NativeElement);
        return new LocatedNode(ToNodeSummary(id, located.Info), located.IdentityKey);
    }

    internal static NodeSummary ToNodeSummary(string elementId, UiaElementInfo info) => new()
    {
        ElementId = elementId,
        Tech = UiaDriver.TechName,
        Role = info.Role,
        Name = info.Name,
        AutomationId = info.AutomationId,
        ClassName = info.ClassName,
        FrameworkId = info.FrameworkId,
        Pid = info.ProcessId,
        Process = info.ProcessName,
        Rect = info.Bounds is { } b ? new Rect(b.X, b.Y, b.Width, b.Height) : null,
        IsOffscreen = info.IsOffscreen,
    };
}
