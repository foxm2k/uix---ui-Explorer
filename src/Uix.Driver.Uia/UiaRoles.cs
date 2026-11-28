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

    private static readonly Dictionary<string, ControlType> s_byRole =
        Enum.GetValues<ControlType>().Where(t => t != ControlType.Unknown)
            .ToDictionary(FromControlType, t => t, StringComparer.OrdinalIgnoreCase);

    public static string FromControlType(ControlType controlType) =>
        controlType == ControlType.Unknown ? "unknown" : controlType.ToString().ToLowerInvariant();

    /// <summary>Role → ControlType (case-insensitive); <c>false</c> for unknown roles and <c>unknown</c>.</summary>
    public static bool TryGetControlType(string role, out ControlType controlType) => s_byRole.TryGetValue(role, out controlType);
}
