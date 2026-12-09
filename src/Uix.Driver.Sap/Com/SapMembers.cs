namespace Uix.Driver.Sap.Com;

/// <summary>How a member is used: read (properties and searches), or changed by an action (S30b).</summary>
public enum SapMemberUse
{
    Read,
    Action,
}

/// <summary>
/// The fixed member allowlists of the SAP driver (SPEC-PHASE6 §11.1, CLAUDE.md invariant 26). Every late-bound call goes through
/// <see cref="SapCall"/>, which accepts only members listed here; the native API refuses <see cref="IsForbidden"/> members a second
/// time. Member names are the public SAP GUI Scripting API's (interface reference only). <c>SapMembersContractTests</c> scans the
/// driver's source: no forbidden name appears outside this file, and every member the code uses is listed.
/// </summary>
public static class SapMembers
{
    // ---- Read: properties ----
    public const string Id = "Id";
    public const string Type = "Type";
    public const string TypeAsNumber = "TypeAsNumber";
    public const string Name = "Name";
    public const string Text = "Text";
    public const string Tooltip = "Tooltip";
    public const string DefaultTooltip = "DefaultTooltip";
    public const string Changeable = "Changeable";
    public const string ScreenLeft = "ScreenLeft";
    public const string ScreenTop = "ScreenTop";
    public const string Width = "Width";
    public const string Height = "Height";
    public const string Children = "Children";
    public const string Count = "Count";
    public const string Handle = "Handle";
    public const string Info = "Info";
    public const string Program = "Program";
    public const string ScreenNumber = "ScreenNumber";
    public const string Transaction = "Transaction";
    public const string SystemName = "SystemName";
    public const string Busy = "Busy";
    public const string DisabledByServer = "DisabledByServer";
    public const string SubType = "SubType";
    public const string IconName = "IconName";
    public const string Selected = "Selected";
    public const string Key = "Key";
    public const string Value = "Value";
    public const string RowCount = "RowCount";
    public const string ColumnCount = "ColumnCount";
    public const string ColumnOrder = "ColumnOrder";
    public const string VisibleRowCount = "VisibleRowCount";
    public const string FirstVisibleRow = "FirstVisibleRow";
    public const string VerticalScrollbar = "VerticalScrollbar";
    public const string Position = "Position";
    public const string Columns = "Columns";
    public const string Title = "Title";
    public const string Entries = "Entries";
    public const string Pos = "Pos";

    // ---- Read: methods (searches and the scripting engine; none of them changes SAP GUI) ----
    public const string GetScriptingEngine = "GetScriptingEngine";
    public const string ElementAt = "ElementAt";
    public const string FindById = "FindById";
    public const string GetCellValue = "GetCellValue";
    public const string GetCell = "GetCell";

    // ---- Actions (S30b, only with a SapActionGrant) ----
    public const string Press = "Press";
    public const string SetFocus = "SetFocus";
    public const string Select = "Select";
    public const string SendVKey = "SendVKey";
    public const string SetCurrentCell = "SetCurrentCell";
    public const string SelectedRows = "SelectedRows";

    /// <summary>Members that only read (properties and side-effect-free methods).</summary>
    public static IReadOnlySet<string> Read { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Id, Type, TypeAsNumber, Name, Text, Tooltip, DefaultTooltip, Changeable, ScreenLeft, ScreenTop, Width, Height, Children, Count,
        Handle, Info, Program, ScreenNumber, Transaction, SystemName, Busy, DisabledByServer, SubType, IconName, Selected, Key, Value,
        RowCount, ColumnCount, ColumnOrder, VisibleRowCount, FirstVisibleRow, VerticalScrollbar, Position, Columns, Title, Entries, Pos, SelectedRows,
        GetScriptingEngine, ElementAt, FindById, GetCellValue, GetCell,
    };

    /// <summary>
    /// Members an action may call or write (S30b, SPEC-PHASE6 §11.8): <c>Press</c>, <c>SetFocus</c>, <c>Select</c>, <c>SendVKey</c>
    /// (named keys on a window only), <c>SetCurrentCell</c>, and the writes <c>Text</c>, <c>Selected</c>, <c>Key</c>, <c>SelectedRows</c>.
    /// </summary>
    public static IReadOnlySet<string> Action { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Press, SetFocus, Select, SendVKey, SetCurrentCell, Text, Selected, Key, SelectedRows,
    };

    /// <summary>
    /// Never called, whatever the policy (SPEC-PHASE6 §11.1): transactions, raw commands, sessions and connections, UI locks, the test
    /// tool mode, recording and the utility object.
    /// </summary>
    public static IReadOnlyList<string> Forbidden { get; } =
    [
        "StartTransaction", "EndTransaction", "SendCommand", "SendCommandAsync", "CreateSession", "CloseSession", "CloseConnection",
        "OpenConnection", "OpenConnectionByConnectionString", "LockSessionUI", "UnlockSessionUI", "TestToolMode", "Utils",
        "Record", "RecordFile", "RecordingIsActive",
    ];

    /// <summary>Forbidden: listed, or starting with <c>OpenConnection</c> or <c>Record</c> (case-insensitive).</summary>
    public static bool IsForbidden(string member) =>
        Forbidden.Contains(member, StringComparer.OrdinalIgnoreCase) ||
        member.StartsWith("OpenConnection", StringComparison.OrdinalIgnoreCase) ||
        member.StartsWith("Record", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="member"/> may be used for <paramref name="use"/> (never a forbidden one).</summary>
    public static bool IsAllowed(string member, SapMemberUse use) =>
        !IsForbidden(member) && (use == SapMemberUse.Read ? Read.Contains(member) : Action.Contains(member));
}
