using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;

namespace Uix.Driver.Msaa;

/// <summary>
/// MSAA/IA2 vocabulary (SPEC-PHASE3 §7). Roles are the English names of the <c>ROLE_SYSTEM_*</c> constants, lower case with
/// hyphens (<c>push-button</c>, <c>list-item</c>, …), never the localized <c>GetRoleText</c>; IA2-only roles (<c>IA2_ROLE_*</c>,
/// e.g. <c>heading</c>, <c>paragraph</c>) supplement them. Keys: <c>name</c>, <c>value</c>, <c>description</c>, <c>class</c>
/// (window class of the element's window), <c>childid</c>, <c>process</c> and the namespace <c>attr</c> (IA2 object attributes).
/// </summary>
public static partial class MsaaVocabulary
{
    public const string Name = "name";
    public const string Value = "value";
    public const string Description = "description";
    public const string Class = "class";
    public const string ChildId = "childid";
    public const string Process = "process";
    public const string AttrNamespace = "attr";
    public const string AttrPrefix = "attr.";

    /// <summary><c>ROLE_SYSTEM_*</c> by value (1 = TITLEBAR … 64 = OUTLINEBUTTON).</summary>
    private static readonly string[] s_systemRoles =
    [
        "", "title-bar", "menu-bar", "scroll-bar", "grip", "sound", "cursor", "caret", "alert", "window", "client", "menu-popup",
        "menu-item", "tool-tip", "application", "document", "pane", "chart", "dialog", "border", "grouping", "separator", "tool-bar",
        "status-bar", "table", "column-header", "row-header", "column", "row", "cell", "link", "help-balloon", "character", "list",
        "list-item", "outline", "outline-item", "page-tab", "property-page", "indicator", "graphic", "static-text", "text",
        "push-button", "check-button", "radio-button", "combo-box", "drop-list", "progress-bar", "dial", "hotkey-field", "slider",
        "spin-button", "diagram", "animation", "equation", "button-dropdown", "button-menu", "button-dropdown-grid", "white-space",
        "page-tab-list", "clock", "split-button", "ip-address", "outline-button",
    ];

    /// <summary><c>IA2_ROLE_*</c> from <c>IA2_ROLE_CANVAS</c> (0x401) on, in IDL order (AccessibleRole.idl).</summary>
    private static readonly string[] s_ia2Roles =
    [
        "canvas", "caption", "check-menu-item", "color-chooser", "date-editor", "desktop-icon", "desktop-pane", "directory-pane",
        "edit-bar", "embedded-object", "endnote", "file-chooser", "font-chooser", "footer", "footnote", "form", "frame", "glass-pane",
        "header", "heading", "icon", "image-map", "input-method-window", "internal-frame", "label", "layered-pane", "note",
        "option-pane", "page", "paragraph", "radio-menu-item", "redundant-object", "root-pane", "ruler", "scroll-pane", "section",
        "shape", "split-pane", "tear-off-menu", "terminal", "text-frame", "toggle-button", "view-port", "complementary-content",
        "landmark", "level-bar", "content-deletion", "content-insertion", "block-quote", "mark", "suggestion", "comment",
    ];

    public const int Ia2RoleBase = 0x401;

    private static readonly HashSet<string> s_systemRoleNames = new(s_systemRoles.Skip(1), StringComparer.OrdinalIgnoreCase);

    /// <summary>A <c>ROLE_SYSTEM_*</c> name (an IA2-only role can never replace such a role, see <see cref="EffectiveRole"/>).</summary>
    public static bool IsSystemRole(string role) => s_systemRoleNames.Contains(role);

    /// <summary><c>STATE_SYSTEM_*</c> bit names (bit 0 = UNAVAILABLE … bit 30 = HASPOPUP), for <c>element.properties</c>.</summary>
    private static readonly string[] s_states =
    [
        "unavailable", "selected", "focused", "pressed", "checked", "mixed", "read-only", "hot-tracked", "default", "expanded",
        "collapsed", "busy", "floating", "marqueed", "animated", "invisible", "offscreen", "sizeable", "moveable", "self-voicing",
        "focusable", "selectable", "linked", "traversed", "multi-selectable", "ext-selectable", "alert-low", "alert-medium",
        "alert-high", "protected", "has-popup",
    ];

    public const int StateInvisible = 0x8000;
    public const int StateOffscreen = 0x10000;
    public const int RoleWindow = 9;
    public const int RoleClient = 10;

    /// <summary>Roles a user acts on (snapshots, SPEC-PHASE5 §5.1); <c>text</c> is MSAA's editable text, <c>static-text</c> is not.</summary>
    private static readonly string[] s_interactiveRoles =
    [
        "push-button", "check-button", "radio-button", "combo-box", "drop-list", "link", "list", "list-item", "outline", "outline-item",
        "page-tab", "menu-item", "text", "slider", "spin-button", "split-button", "button-dropdown", "button-menu",
        "button-dropdown-grid", "hotkey-field", "ip-address", "outline-button", "check-menu-item", "radio-menu-item", "toggle-button",
        "date-editor", "edit-bar",
    ];

    /// <summary>Keys read for every candidate (all MSAA keys are cheap getters, there is nothing on demand).</summary>
    public static DriverVocabulary Vocabulary { get; } = new(
        s_systemRoles.Skip(1).Concat(s_ia2Roles), [Name, Value, Description, Class, ChildId, Process], caseInsensitive: true,
        namespaces: [AttrNamespace], interactiveRoles: s_interactiveRoles);

    /// <summary>
    /// Generator profile: IA2 <c>id</c>, the name, the description, then the child id (a position, but stable within a list; better
    /// than <c>:nth</c> because it also works for simple elements). Spatial anchors use static texts by name.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = ["attr.id", Name, Description, ChildId],
        AnchorBaseKeys = [Process],
        AnchorKeys = [Class, Name],
        LabelRoles = ["static-text", "label"],
        LabelKeys = [Name],
        IsVolatile = IsVolatile,
    };

    /// <summary>Generic volatility; a child id is a position, not an accident of the run, and never counts as volatile.</summary>
    public static bool IsVolatile(string key, string value) =>
        !string.Equals(key, ChildId, StringComparison.OrdinalIgnoreCase) && ValueStability.LooksVolatile(value);

    public static IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, MsaaDriver.TechName);

    /// <summary>Canonical role of an MSAA role value (<c>ROLE_SYSTEM_*</c>), or <c>role-&lt;n&gt;</c> for unknown numbers.</summary>
    public static string RoleName(int role) =>
        role > 0 && role < s_systemRoles.Length ? s_systemRoles[role]
        : role >= Ia2RoleBase && role < Ia2RoleBase + s_ia2Roles.Length ? s_ia2Roles[role - Ia2RoleBase]
        : "role-" + role.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Canonical role of a string role (servers may answer <c>get_accRole</c> with a BSTR): lower case, runs of other characters as
    /// one hyphen.
    /// </summary>
    public static string RoleName(string role)
    {
        var builder = new StringBuilder(role.Length);
        foreach (var c in role.Trim())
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

        return builder.ToString().TrimEnd('-') is { Length: > 0 } name ? name : "role-unknown";
    }

    /// <summary>
    /// The role an element reports: an IA2-only role (<c>IA2_ROLE_*</c> ≥ 0x401) wins, because MSAA can only approximate it;
    /// otherwise the MSAA role.
    /// </summary>
    public static string EffectiveRole(int msaaRole, string? msaaRoleText, int? ia2Role) =>
        ia2Role is >= Ia2RoleBase ? RoleName(ia2Role.Value)
        : msaaRoleText is not null ? RoleName(msaaRoleText)
        : RoleName(msaaRole);

    /// <summary>The set <c>STATE_SYSTEM_*</c> bits by name, e.g. <c>focusable, offscreen</c>.</summary>
    public static string StateNames(int state)
    {
        var names = new List<string>();
        for (var bit = 0; bit < s_states.Length; bit++)
        {
            if ((state & (1 << bit)) != 0)
            {
                names.Add(s_states[bit]);
            }
        }

        return string.Join(", ", names);
    }

    /// <summary>
    /// Parses an IA2 object attribute string (<c>name:value;name:value;</c>; spec/objectattributes.md: <c>\</c>, <c>:</c>,
    /// <c>,</c>, <c>=</c> and <c>;</c> are escaped with a backslash). Names are compared case-insensitively and kept in their
    /// first spelling (lower-cased for the key); an empty value stays empty (the attribute is present, <c>[attr.x]</c> matches).
    /// Malformed parts (no colon) are skipped.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseAttributes(string? text)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var name = new StringBuilder();
        var value = new StringBuilder();
        var inValue = false;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || (text[i] == ';'))
            {
                if (inValue && name.Length > 0 && seen.Add(name.ToString()))
                {
                    result.Add(new(name.ToString().ToLowerInvariant(), value.ToString()));
                }

                name.Clear();
                value.Clear();
                inValue = false;
                continue;
            }

            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                (inValue ? value : name).Append(text[++i]);
            }
            else if (c == ':' && !inValue)
            {
                inValue = true;
            }
            else
            {
                (inValue ? value : name).Append(c);
            }
        }

        return result;
    }

    /// <summary>Attribute names that are selector identifiers (<c>attr.&lt;name&gt;</c> is addressable, SPEC-PHASE3 §4.1).</summary>
    public static bool IsAddressable(string attributeName) => IdentName().IsMatch(attributeName);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentName();
}
