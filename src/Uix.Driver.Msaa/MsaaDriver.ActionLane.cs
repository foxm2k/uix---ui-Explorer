using Uix.Driver.Msaa.Interop;
using Uix.Platform.Windows;
using Uix.Platform.Windows.Threading;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa;

/// <summary>Lane work of the action support (S21b): getters only here; the mutating calls live in <c>Actions/MsaaActionCalls</c>.</summary>
public sealed unsafe partial class MsaaDriver
{
    /// <summary><c>STATE_SYSTEM_PROTECTED</c>: a password field; its value is never read.</summary>
    public const int StateProtected = 0x20000000;

    // Never bind (review S21b): action handles come from fresh selector matches and hit tests, not from the element registry, so a
    // bound reference would never be released and would keep the lane alive (invariant 15).
    private MsaaActionFacts ActionFacts(MsaaCall call, MsaaHandle handle)
    {
        var (info, pointer) = Describe(call, handle, bind: false);
        var obj = (IAccessible*)pointer;
        var childId = info.Path.ChildId;
        var action = AccessibleCalls.GetDefaultAction(obj, childId, out var name) == AccessibleCalls.SOk && !string.IsNullOrEmpty(name) ? name : null;
        var readable = (info.State & StateProtected) == 0 && AccessibleCalls.GetValue(obj, childId, out _) >= 0;
        return new MsaaActionFacts(
            info.Role, info.RoleValue, info.State, info.Bounds, action, readable, info.ProcessId, (long)WindowProbe.RootOf((nint)info.Path.Window),
            info.Path.IsSimple);
    }

    private string? ValueOf(MsaaCall call, MsaaHandle handle)
    {
        var (info, pointer) = Describe(call, handle, bind: false);
        if ((info.State & StateProtected) != 0)
        {
            return null;
        }

        return AccessibleCalls.GetValue((IAccessible*)pointer, info.Path.ChildId, out var value) >= 0 ? value ?? "" : null;
    }

    private T ActOnLane<T>(MsaaContext context, WorkerLane lane, MsaaHandle handle, Func<MsaaActionTarget, DispatchGate, T> work, DispatchGate gate)
    {
        context.Lane ??= lane;
        context.DrainReleases();

        // Never cancelled from outside: before the dispatch the gate decides (abandoned → Begin throws), after it nothing is cancelled.
        using var call = new MsaaCall(context, CancellationToken.None);
        try
        {
            var (info, pointer) = Describe(call, handle, bind: false);
            return work(new MsaaActionTarget(call, pointer, info), gate);
        }
        catch (MsaaComException ex) when (!gate.HasBegun)
        {
            throw MsaaErrors.ToException(ex.HResult32, "action target");
        }
    }
}
