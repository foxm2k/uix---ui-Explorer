using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Core.Selectors.Generation;

namespace Uix.Driver.Sap;

/// <summary>
/// SAP GUI vocabulary (SPEC-PHASE6 §11.4). Roles are the scripting <c>Type</c> without <c>Gui</c>, lower case with hyphens
/// (<c>text-field</c>, <c>ctext-field</c>, <c>password-field</c>, <c>table-control</c>, <c>okcode-field</c>, …); a <c>GuiShell</c> is named by
/// its <c>SubType</c> (<c>grid-view</c>, <c>tree</c>, …); unknown types are <c>type-&lt;TypeAsNumber&gt;</c>. Tables and grids have virtual
/// children <c>row</c> and <c>cell</c>. Keys: <c>id</c> (relative to the session, e.g. <c>wnd[0]/usr/txtRSYST-BNAME</c>), <c>name</c> (DDIC
/// field name), <c>text</c>, <c>tooltip</c>, <c>type</c> (raw, <c>GuiTextField</c>), <c>subtype</c>, <c>iconname</c>, <c>process</c>, and
/// <c>row</c>/<c>column</c> for virtual nodes.
/// </summary>
public static class SapVocabulary
{
    public const string Id = "id";
    public const string Name = "name";
    public const string Text = "text";
    public const string Tooltip = "tooltip";
    public const string Type = "type";
    public const string SubType = "subtype";
    public const string IconName = "iconname";
    public const string Process = "process";
    public const string Row = "row";
    public const string Column = "column";

    public const string RowRole = "row";
    public const string CellRole = "cell";
    public const string PasswordRole = "password-field";
    public const string OkCodeRole = "okcode-field";
    public const string GridRole = "grid-view";
    public const string TableRole = "table-control";
    public const string MainWindowRole = "main-window";
    public const string ModalWindowRole = "modal-window";

    private static readonly Dictionary<string, string> s_roles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GuiApplication"] = "application",
        ["GuiConnection"] = "connection",
        ["GuiSession"] = "session",
        ["GuiMainWindow"] = MainWindowRole,
        ["GuiModalWindow"] = ModalWindowRole,
        ["GuiFrameWindow"] = "frame-window",
        ["GuiMessageWindow"] = "message-window",
        ["GuiUserArea"] = "user-area",
        ["GuiTextField"] = "text-field",
        ["GuiCTextField"] = "ctext-field",
        ["GuiPasswordField"] = PasswordRole,
        ["GuiButton"] = "button",
        ["GuiLabel"] = "label",
        ["GuiCheckBox"] = "check-box",
        ["GuiRadioButton"] = "radio-button",
        ["GuiComboBox"] = "combo-box",
        ["GuiTabStrip"] = "tab-strip",
        ["GuiTab"] = "tab",
        ["GuiTableControl"] = TableRole,
        ["GuiToolbar"] = "toolbar",
        ["GuiMenubar"] = "menubar",
        ["GuiMenu"] = "menu",
        ["GuiContextMenu"] = "context-menu",
        ["GuiStatusbar"] = "statusbar",
        ["GuiStatusPane"] = "status-pane",
        ["GuiOkCodeField"] = OkCodeRole,
        ["GuiTitlebar"] = "titlebar",
        ["GuiSimpleContainer"] = "simple-container",
        ["GuiScrollContainer"] = "scroll-container",
        ["GuiListContainer"] = "list-container",
        ["GuiSplitterContainer"] = "splitter-container",
        ["GuiCustomControl"] = "custom-control",
        ["GuiContainerShell"] = "container-shell",
        ["GuiDockShell"] = "dock-shell",
        ["GuiSplitterShell"] = "splitter-shell",
        ["GuiDialogShell"] = "dialog-shell",
        ["GuiGOSShell"] = "gos-shell",
        ["GuiBox"] = "box",
        ["GuiShell"] = "shell",
        ["GuiScrollbar"] = "scrollbar",
        ["GuiVHViewSwitch"] = "vh-view-switch",
    };

    /// <summary>Roles of a <c>GuiShell</c> by <c>SubType</c>.</summary>
    private static readonly Dictionary<string, string> s_shellRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GridView"] = GridRole,
        ["Tree"] = "tree",
        ["Toolbar"] = "toolbar-control",
        ["TextEdit"] = "text-edit",
        ["HTMLViewer"] = "html-viewer",
        ["Picture"] = "picture",
        ["Calendar"] = "calendar",
        ["Chart"] = "chart",
        ["Splitter"] = "splitter",
        ["ApoGrid"] = "apo-grid",
        ["BarChart"] = "bar-chart",
        ["ColorSelector"] = "color-selector",
        ["ComboBoxControl"] = "combo-box-control",
        ["Map"] = "map",
        ["Netchart"] = "netchart",
        ["OfficeIntegration"] = "office-integration",
        ["SAPChart"] = "sap-chart",
        ["Stage"] = "stage",
        ["InputFieldControl"] = "input-field-control",
    };

    /// <summary>Roles a user acts on (snapshots, SPEC-PHASE5 §5.1).</summary>
    private static readonly string[] s_interactiveRoles =
    [
        "text-field", "ctext-field", PasswordRole, "button", "check-box", "radio-button", "combo-box", "tab", OkCodeRole, "menu",
        "context-menu", CellRole, "text-edit", "tree", "toolbar-control", "input-field-control", "combo-box-control",
    ];

    /// <summary>Types that hold their components in <c>Children</c> (anything else is read as a leaf).</summary>
    private static readonly HashSet<string> s_containers = new(StringComparer.OrdinalIgnoreCase)
    {
        "GuiApplication", "GuiConnection", "GuiSession", "GuiMainWindow", "GuiModalWindow", "GuiFrameWindow", "GuiMessageWindow",
        "GuiUserArea", "GuiToolbar", "GuiMenubar", "GuiMenu", "GuiContextMenu", "GuiStatusbar", "GuiTitlebar", "GuiTabStrip", "GuiTab",
        "GuiSimpleContainer", "GuiScrollContainer", "GuiListContainer", "GuiSplitterContainer", "GuiCustomControl", "GuiContainerShell",
        "GuiDockShell", "GuiSplitterShell", "GuiDialogShell", "GuiBox",
    };

    public static DriverVocabulary Vocabulary { get; } = new(
        s_roles.Values.Concat(s_shellRoles.Values).Append(RowRole).Append(CellRole).Distinct(),
        [Id, Name, Text, Tooltip, Type, SubType, IconName, Process, Row, Column], caseInsensitive: true,
        interactiveRoles: s_interactiveRoles);

    /// <summary>
    /// Generator profile (SPEC-PHASE6 §11.4): <c>name</c> (DDIC field name, with the role), then <c>id</c>, <c>text</c>, <c>tooltip</c>, and
    /// <c>row</c>/<c>column</c> for cells; labels serve as spatial anchors by text. Window titles and status texts change, so the anchor is
    /// the host window, never SAP's own title.
    /// </summary>
    public static GeneratorProfile Generation { get; } = new()
    {
        TargetKeys = [Name, Id, Text, Tooltip, Row, Column],
        AnchorBaseKeys = [Process],
        AnchorKeys = [Name, Id],
        LabelRoles = ["label"],
        LabelKeys = [Text],
        IsVolatile = IsVolatile,
    };

    /// <summary>Ids and positions are structural, never volatile; other values use the generic rule.</summary>
    public static bool IsVolatile(string key, string value) =>
        !string.Equals(key, Id, StringComparison.OrdinalIgnoreCase) && !string.Equals(key, Row, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(key, Column, StringComparison.OrdinalIgnoreCase) && ValueStability.LooksVolatile(value);

    public static IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, SapDriver.TechName);

    /// <summary>The role of a component: by <c>Type</c> (a <c>GuiShell</c> by <c>SubType</c>), else <c>type-&lt;TypeAsNumber&gt;</c>.</summary>
    public static string RoleOf(string? type, string? subType, long typeAsNumber)
    {
        if (string.Equals(type, "GuiShell", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrEmpty(subType) && s_shellRoles.TryGetValue(subType, out var shell) ? shell : "shell";
        }

        return type is not null && s_roles.TryGetValue(type, out var role) ? role : "type-" + typeAsNumber.ToString(CultureInfo.InvariantCulture);
    }

    public static bool IsContainerType(string? type) => type is not null && s_containers.Contains(type);

    public static bool IsWindowType(string? type) => type is "GuiMainWindow" or "GuiModalWindow" or "GuiFrameWindow" or "GuiMessageWindow";

    /// <summary>A field whose text is a secret (SPEC-PHASE6 §11.6): its <c>Text</c> is never read.</summary>
    public static bool IsSensitiveType(string? type) => string.Equals(type, "GuiPasswordField", StringComparison.OrdinalIgnoreCase);

    /// <summary>Text fields whose <c>Text</c> is the user's input (S30b: <c>type</c>, recorder values).</summary>
    public static bool IsFieldType(string? type) => type is "GuiTextField" or "GuiCTextField" or "GuiPasswordField" or "GuiOkCodeField";

    public static bool IsGrid(string? type, string? subType) =>
        string.Equals(type, "GuiShell", StringComparison.OrdinalIgnoreCase) && string.Equals(subType, "GridView", StringComparison.OrdinalIgnoreCase);

    public static bool IsTableControl(string? type) => string.Equals(type, "GuiTableControl", StringComparison.OrdinalIgnoreCase);

    /// <summary>Types with an <c>IconName</c> worth reading (buttons, tabs, labels).</summary>
    public static bool HasIcon(string? type) => type is "GuiButton" or "GuiTab" or "GuiLabel";

    /// <summary>Types with a <c>Selected</c> state.</summary>
    public static bool HasSelected(string? type) => type is "GuiCheckBox" or "GuiRadioButton" or "GuiTab";
}
