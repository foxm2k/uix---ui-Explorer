using System.Text;
using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Driver.Java;

/// <summary>
/// Java Access Bridge vocabulary (SPEC-PHASE3 §8). Roles are the English display names of <c>javax.accessibility.AccessibleRole</c>
/// (<c>role_en_US</c>, never the localized role), lower case with hyphens: <c>push-button</c>, <c>text</c>, <c>page-tab</c>,
/// <c>frame</c>, … Keys: <c>name</c>, <c>description</c>, <c>vname</c> (the bridge's virtual name, e.g. from a label; read on demand),
/// <c>process</c>. No <c>attr</c> namespace.
/// </summary>
public static class JavaVocabulary
{
    public const string Name = "name";
    public const string Description = "description";
    public const string VirtualName = "vname";
    public const string Process = "process";

    /// <summary><c>AccessibleRole.toDisplayString(Locale.US)</c> of the JDK roles, canonical.</summary>
    private static readonly string[] s_roles =
    [
        "alert", "awt-component", "canvas", "check-box", "color-chooser", "column-header", "combo-box", "date-editor", "desktop-icon",
        "desktop-pane", "dialog", "directory-pane", "editbar", "file-chooser", "filler", "font-chooser", "footer", "frame", "glass-pane",
        "group-box", "header", "html-container", "hyperlink", "icon", "internal-frame", "label", "layered-pane", "list", "list-item",
        "menu", "menu-bar", "menu-item", "option-pane", "page-tab", "page-tab-list", "panel", "paragraph", "password-text",
        "popup-menu", "progress-bar", "progress-monitor", "push-button", "radio-button", "root-pane", "row-header", "ruler",
        "scroll-bar", "scroll-pane", "separator", "slider", "spin-box", "split-pane", "status-bar", "swing-component", "table", "text",
        "toggle-button", "tool-bar", "tool-tip", "tree", "unknown", "viewport", "window",
    ];

    /// <summary>Roles a user acts on (snapshots, SPEC-PHASE5 §5.1).</summary>
    private static readonly string[] s_interactiveRoles =
    [
        "check-box", "combo-box", "date-editor", "editbar", "hyperlink", "list", "list-item", "menu", "menu-item", "page-tab",
        "password-text", "push-button", "radio-button", "slider", "spin-box", "table", "text", "toggle-button", "tree",
    ];

    public static DriverVocabulary Vocabulary { get; } = new(
        s_roles, [Name, Description, VirtualName, Process], caseInsensitive: true, interactiveRoles: s_interactiveRoles);

    /// <summary>
    /// Generator profile: the name, the virtual name (unnamed fields next to a label), the description; then intermediate anchors by
    /// name and spatial anchors on labels.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = [Name, VirtualName, Description],
        AnchorBaseKeys = [Process],
        AnchorKeys = [Name],
        LabelRoles = ["label"],
        LabelKeys = [Name],
    };

    public static IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, JavaDriver.TechName);

    /// <summary>
    /// Canonical role of a <c>role_en_US</c> string: lower case, every run of other characters one hyphen
    /// (<c>push button</c> → <c>push-button</c>, <c>AWT component</c> → <c>awt-component</c>).
    /// </summary>
    public static string RoleName(string? roleEnUs)
    {
        if (string.IsNullOrWhiteSpace(roleEnUs))
        {
            return "unknown";
        }

        var builder = new StringBuilder(roleEnUs.Length);
        foreach (var c in roleEnUs.Trim())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        return builder.ToString().TrimEnd('-') is { Length: > 0 } name ? name : "unknown";
    }

    /// <summary>The comma-separated <c>states_en_US</c> as a set (<c>enabled,focusable,visible,showing</c>).</summary>
    public static IReadOnlySet<string> States(string? statesEnUs) =>
        (statesEnUs ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a segment reads the on-demand key <c>vname</c> (filters or requested generator keys).</summary>
    public static bool NeedsVirtualName(Segment segment, IReadOnlyCollection<string>? keys) =>
        segment.Filters.Any(f => string.Equals(f.Key, VirtualName, StringComparison.OrdinalIgnoreCase)) ||
        (keys?.Contains(VirtualName, StringComparer.OrdinalIgnoreCase) ?? false);
}
