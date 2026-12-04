using System.Runtime.InteropServices;
using Uix.Driver.Msaa.Interop;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Uix.Driver.Msaa.Actions;

/// <summary>
/// The only mutating <c>IAccessible</c> calls of the MSAA driver (S21b, SPEC-PHASE4 §6.3): <c>accDoDefaultAction</c>, <c>accSelect</c>
/// and <c>put_accValue</c> on raw pointers, called by <see cref="MsaaActionExecutor"/> on the STA lane that owns the pointer. A daemon
/// without actions never creates the executor (CLAUDE.md invariant 8); the read paths stay getter-only (<c>MsaaReadOnlyContractTests</c>
/// allows these calls only in <c>Uix.Driver.Msaa/Actions</c>).
/// </summary>
internal static unsafe class MsaaActionCalls
{
    public const int SelFlagTakeFocus = 0x1;
    public const int SelFlagTakeSelection = 0x2;
    public const int SelFlagAddSelection = 0x8;

    public const int ENotImpl = unchecked((int)0x80004001);
    public const int DispEMemberNotFound = unchecked((int)0x80020003);

    /// <summary>The server does not implement the call (nothing was done).</summary>
    public static bool IsNotImplemented(int hr) => hr is ENotImpl or DispEMemberNotFound;

    public static int DoDefaultAction(IAccessible* acc, int childId) =>
        (int)Vtbl(acc)->accDoDefaultAction_26(acc, AccessibleCalls.ChildVariant(childId));

    public static int Select(IAccessible* acc, int flags, int childId) =>
        (int)Vtbl(acc)->accSelect_22(acc, flags, AccessibleCalls.ChildVariant(childId));

    public static int PutValue(IAccessible* acc, int childId, string value)
    {
        var bstr = Marshal.StringToBSTR(value);
        try
        {
            return (int)Vtbl(acc)->put_accValue_28(acc, AccessibleCalls.ChildVariant(childId), new BSTR((char*)bstr));
        }
        finally
        {
            // The BSTR held the text: clear it before freeing (CLAUDE.md invariant 19, no copy of the text stays behind).
            new Span<char>((char*)bstr, value.Length).Clear();
            Marshal.FreeBSTR(bstr);
        }
    }

    private static IAccessible.Vtbl* Vtbl(IAccessible* acc) => *(IAccessible.Vtbl**)acc;
}
