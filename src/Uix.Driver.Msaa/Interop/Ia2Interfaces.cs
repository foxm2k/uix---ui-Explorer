// IAccessible2 declarations, transcribed from the public IAccessible2 IDL (api/Accessible2.idl, api/Accessible2_2.idl of
// https://github.com/LinuxA11y/IAccessible2):
//
//   Copyright (c) 2007, 2013 Linux Foundation
//   Copyright (c) 2006 IBM Corporation
//   Copyright (c) 2000, 2006 Sun Microsystems, Inc.
//   All rights reserved. BSD-3-Clause.
//
//   Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following
//   conditions are met: (1) Redistributions of source code must retain the above copyright notice, this list of conditions and
//   the following disclaimer. (2) Redistributions in binary form must reproduce the above copyright notice, this list of
//   conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
//   (3) Neither the name of the Linux Foundation nor the names of its contributors may be used to endorse or promote products
//   derived from this software without specific prior written permission.
//
//   THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING,
//   BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT
//   SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
//   DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
//   INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
//   NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
//
// The cross-process proxy is Windows' own ia2comproxy.dll; nothing of it is shipped. IDispatch, IAccessible (oleacc.idl) and
// IServiceProvider (servprov.idl) are declared here only as the base vtable layout of IAccessible2 and for the MSAA TestApp's
// server objects (which link this file). The driver calls plain MSAA through CsWin32 and only the IA2 getters through these
// interfaces; methods that change the target (accDoDefaultAction, accSelect, put_*, scrollTo*) are declared for the vtable but
// never called by Uix (read-only, MsaaReadOnlyContractTests).
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Uix.Driver.Msaa.Interop;

/// <summary>The four IDispatch slots in front of IAccessible's own methods (dual interface).</summary>
[GeneratedComInterface]
[Guid("00020400-0000-0000-C000-000000000046")]
internal partial interface IDispatchSlots
{
    [PreserveSig] int GetTypeInfoCount(out uint count);

    [PreserveSig] int GetTypeInfo(uint index, uint lcid, out nint typeInfo);

    [PreserveSig] int GetIDsOfNames(in Guid riid, nint names, uint count, uint lcid, nint dispIds);

    [PreserveSig] int Invoke(int dispId, in Guid riid, uint lcid, ushort flags, nint dispParams, nint result, nint excepInfo, nint argErr);
}

/// <summary>IAccessible (oleacc.idl) in vtable order; interface outputs as raw pointers (the caller owns one reference).</summary>
[GeneratedComInterface]
[Guid("618736E0-3C3D-11CF-810C-00AA00389B71")]
internal partial interface IAccessibleCom : IDispatchSlots
{
    [PreserveSig] int get_accParent(out nint parent);

    [PreserveSig] int get_accChildCount(out int count);

    [PreserveSig] int get_accChild(ComVariant child, out nint dispatch);

    [PreserveSig] int get_accName(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? name);

    [PreserveSig] int get_accValue(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? value);

    [PreserveSig] int get_accDescription(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? description);

    [PreserveSig] int get_accRole(ComVariant child, out ComVariant role);

    [PreserveSig] int get_accState(ComVariant child, out ComVariant state);

    [PreserveSig] int get_accHelp(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? help);

    [PreserveSig] int get_accHelpTopic([MarshalAs(UnmanagedType.BStr)] out string? helpFile, ComVariant child, out int topic);

    [PreserveSig] int get_accKeyboardShortcut(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? shortcut);

    [PreserveSig] int get_accFocus(out ComVariant child);

    [PreserveSig] int get_accSelection(out ComVariant children);

    [PreserveSig] int get_accDefaultAction(ComVariant child, [MarshalAs(UnmanagedType.BStr)] out string? action);

    [PreserveSig] int accSelect(int flags, ComVariant child);

    [PreserveSig] int accLocation(out int left, out int top, out int width, out int height, ComVariant child);

    [PreserveSig] int accNavigate(int direction, ComVariant start, out ComVariant end);

    [PreserveSig] int accHitTest(int x, int y, out ComVariant child);

    [PreserveSig] int accDoDefaultAction(ComVariant child);

    [PreserveSig] int put_accName(ComVariant child, [MarshalAs(UnmanagedType.BStr)] string? name);

    [PreserveSig] int put_accValue(ComVariant child, [MarshalAs(UnmanagedType.BStr)] string? value);
}

/// <summary>IServiceProvider (servprov.idl): IA2 is reached via <c>QueryService(IID_IAccessible, IID_IAccessible2)</c>.</summary>
[GeneratedComInterface]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
internal partial interface IServiceProviderCom
{
    [PreserveSig] int QueryService(in Guid service, in Guid riid, out nint obj);
}

/// <summary>IA2Locale: three BSTRs (language, country, variant); owned by the caller.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Ia2Locale
{
    public nint Language;
    public nint Country;
    public nint Variant;
}

/// <summary>IAccessible2 (Accessible2.idl, 18 methods in IDL order).</summary>
[GeneratedComInterface]
[Guid("E89F726E-C4F4-4c19-BB19-B647D7FA8478")]
internal partial interface IAccessible2Com : IAccessibleCom
{
    [PreserveSig] int get_nRelations(out int count);

    [PreserveSig] int get_relation(int index, out nint relation);

    [PreserveSig] int get_relations(int max, nint relations, out int count);

    [PreserveSig] int role(out int role);

    [PreserveSig] int scrollTo(int scrollType);

    [PreserveSig] int scrollToPoint(int coordinateType, int x, int y);

    [PreserveSig] int get_groupPosition(out int level, out int similarItems, out int position);

    [PreserveSig] int get_states(out int states);

    [PreserveSig] int get_extendedRole([MarshalAs(UnmanagedType.BStr)] out string? role);

    [PreserveSig] int get_localizedExtendedRole([MarshalAs(UnmanagedType.BStr)] out string? role);

    [PreserveSig] int get_nExtendedStates(out int count);

    [PreserveSig] int get_extendedStates(int max, out nint states, out int count);

    [PreserveSig] int get_localizedExtendedStates(int max, out nint states, out int count);

    [PreserveSig] int get_uniqueID(out int id);

    [PreserveSig] int get_windowHandle(out nint hwnd);

    [PreserveSig] int get_indexInParent(out int index);

    [PreserveSig] int get_locale(out Ia2Locale locale);

    [PreserveSig] int get_attributes([MarshalAs(UnmanagedType.BStr)] out string? attributes);
}

/// <summary>IAccessible2_2 (Accessible2_2.idl).</summary>
[GeneratedComInterface]
[Guid("6C9430E9-299D-4E6F-BD01-A82A1E88D3FF")]
internal partial interface IAccessible2_2Com : IAccessible2Com
{
    [PreserveSig] int get_attribute([MarshalAs(UnmanagedType.BStr)] string name, out ComVariant attribute);

    [PreserveSig] int get_accessibleWithCaret(out nint accessible, out int caretOffset);

    [PreserveSig] int get_relationTargetsOfType([MarshalAs(UnmanagedType.BStr)] string type, int max, out nint targets, out int count);
}

/// <summary>Interface ids and constants of MSAA and IA2.</summary>
internal static class MsaaIds
{
    public static readonly Guid IAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");
    public static readonly Guid IAccessible2 = new("E89F726E-C4F4-4c19-BB19-B647D7FA8478");
    public static readonly Guid IAccessible2_2 = new("6C9430E9-299D-4E6F-BD01-A82A1E88D3FF");
    public static readonly Guid IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IDispatch = new("00020400-0000-0000-C000-000000000046");

    public const int ObjIdWindow = 0;
    public const int ObjIdClient = -4;
    public const int ChildIdSelf = 0;

    /// <summary>IA2_STATE_DEFUNCT: the object no longer exists (servers answer it before they disconnect).</summary>
    public const int Ia2StateDefunct = 0x4;
}
