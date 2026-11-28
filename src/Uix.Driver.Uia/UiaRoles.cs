using FlaUI.Core.Definitions;

namespace Uix.Driver.Uia;

/// <summary>UIA vocabulary: role = lower-case ControlType name (SPEC §5.2).</summary>
public static class UiaRoles
{
    private static readonly HashSet<string> s_contentHosts =
    [
        "button", "splitbutton", "hyperlink", "menuitem", "tabitem", "listitem", "treeitem",
        "checkbox", "radiobutton", "dataitem", "headeritem",
    ];

    /// <summary>Clickable controls whose text/image children are mere content (picker promotes to the control).</summary>
    public static bool IsContentHost(string role) => s_contentHosts.Contains(role);

    public static string FromControlType(ControlType controlType) =>
        controlType == ControlType.Unknown ? "unknown" : controlType.ToString().ToLowerInvariant();
}
