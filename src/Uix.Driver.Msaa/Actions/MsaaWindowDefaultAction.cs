using Uix.Driver.Msaa.Interop;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa.Actions;

/// <summary>
/// MSAA default action on a window's client object for the UIA executor (<c>uia.msaaDefaultAction</c>, SPEC-PHASE4 §5.8/§6.1,
/// decision D2): WinForms controls with an own window answer <c>accDoDefaultAction</c> through oleacc without blocking the process
/// behind a modal dialog (probe P2). Part of the action executors only (a daemon without actions never calls it); the read paths
/// of the MSAA driver stay getter-only (<c>MsaaReadOnlyContractTests</c>).
/// </summary>
public static unsafe class MsaaWindowDefaultAction
{
    private const int ObjidClient = -4;

    /// <summary>
    /// Runs the default action of the window's client object (<c>CHILDID_SELF</c>). Must be called on an STA thread; the call may
    /// take long (it returns when the target's handler returns, e.g. after a dialog was shown).
    /// </summary>
    /// <param name="beforeDispatch">Runs after the checks, right before <c>accDoDefaultAction</c> (the action's dispatch point).</param>
    /// <exception cref="NotSupportedException">The window has no accessible object or no default action (nothing was done).</exception>
    /// <exception cref="MsaaComException">The default action failed.</exception>
    public static void Run(nint windowHandle, Action beforeDispatch)
    {
        ArgumentNullException.ThrowIfNull(beforeDispatch);
        var hr = AccessibleCalls.FromWindow(windowHandle, ObjidClient, out var acc);
        if (hr < 0)
        {
            throw new NotSupportedException($"The window has no accessible client object (0x{hr:X8}).");
        }

        try
        {
            if (AccessibleCalls.GetDefaultAction(acc, 0, out var name) != AccessibleCalls.SOk || string.IsNullOrEmpty(name))
            {
                throw new NotSupportedException("The window's accessible object has no default action.");
            }

            beforeDispatch();
            var vtbl = *(IAccessible.Vtbl**)acc;
            var result = (int)vtbl->accDoDefaultAction_26(acc, AccessibleCalls.ChildVariant(0));
            if (result < 0)
            {
                throw new MsaaComException("accDoDefaultAction", result);
            }
        }
        finally
        {
            AccessibleCalls.Release(acc);
        }
    }
}
