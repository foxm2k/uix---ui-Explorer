using System.Globalization;
using Uix.Core.Drivers;

namespace Uix.Driver.Sap;

public enum SapHandleKind
{
    /// <summary>The driver root (its children are the windows of all SAP sessions).</summary>
    Root,

    /// <summary>A scripting component, found again by <c>FindById</c> on its session.</summary>
    Component,

    /// <summary>A virtual row of a table control or grid (<see cref="SapHandle.Id"/> = the table).</summary>
    Row,

    /// <summary>A virtual cell of a table control or grid.</summary>
    Cell,
}

/// <summary>
/// Locator of a SAP element (pure data, SPEC-PHASE6 §11.4): process, session, id relative to the session, and the screen
/// (<c>Info.Program</c>, <c>Info.ScreenNumber</c>) it was read on. Nothing to release: every call finds the component again with
/// <c>FindById</c> on the STA lane of its process; COM references live only for one call or in the lane's cache (invariant 15).
/// </summary>
/// <param name="Window">The SAP window (top-level HWND) the element belongs to: <c>WM_NULL</c> probe and routing.</param>
/// <param name="SessionPath">Full id of the session, e.g. <c>/app/con[0]/ses[0]</c>.</param>
/// <param name="Id">Id relative to the session (<c>wnd[0]/usr/txtRSYST-BNAME</c>); for rows and cells the table's id.</param>
/// <param name="Row">Absolute row of a virtual row or cell.</param>
/// <param name="Column">Technical column name of a virtual cell.</param>
public sealed record SapHandle(
    SapHandleKind Kind, int ProcessId, long Window, string SessionPath, string Id, string Program, int Screen, int Row = -1, string? Column = null)
{
    public static SapHandle DriverRoot { get; } = new(SapHandleKind.Root, 0, 0, "", "", "", 0);

    public bool IsDriverRoot => Kind == SapHandleKind.Root;

    /// <summary>A window object (<c>wnd[n]</c>), the entry root of its HWND.</summary>
    public bool IsWindowObject => Kind == SapHandleKind.Component && Id.StartsWith("wnd[", StringComparison.Ordinal) && Id.IndexOf('/', StringComparison.Ordinal) < 0;

    /// <summary>Stable for the element's lifetime: process, session, id, screen and row/column (another screen = another element).</summary>
    public string Identity => Kind switch
    {
        SapHandleKind.Root => "sap",
        SapHandleKind.Row => $"{Base}#r{Row.ToString(CultureInfo.InvariantCulture)}",
        SapHandleKind.Cell => $"{Base}#r{Row.ToString(CultureInfo.InvariantCulture)}/{Column}",
        _ => Base,
    };

    private string Base => $"p{ProcessId.ToString(CultureInfo.InvariantCulture)}{SessionPath}/{Id}@{Program}/{Screen.ToString(CultureInfo.InvariantCulture)}";

    public SapHandle RowOf(int row) => this with { Kind = SapHandleKind.Row, Row = row, Column = null };

    public SapHandle CellOf(int row, string column) => this with { Kind = SapHandleKind.Cell, Row = row, Column = column };

    /// <summary>The window object (<c>wnd[n]</c>) the element lies in.</summary>
    public SapHandle WindowObject
    {
        get
        {
            var slash = Id.IndexOf('/', StringComparison.Ordinal);
            return this with { Kind = SapHandleKind.Component, Id = slash < 0 ? Id : Id[..slash], Row = -1, Column = null };
        }
    }

    /// <summary>The table of a row or cell (itself otherwise).</summary>
    public SapHandle Table => this with { Kind = SapHandleKind.Component, Row = -1, Column = null };

    public override string ToString() => Identity;
}

/// <summary>What one read of an element gives (all values read on the lane; the password field's text never).</summary>
public sealed record SapElementInfo(
    string Role,
    string Type,
    long TypeAsNumber,
    string Id,
    string? Name,
    string? Text,
    string? Tooltip,
    string? SubType,
    string? IconName,
    bool Changeable,
    bool? Selected,
    NodeBounds? Bounds,
    bool IsOffscreen,
    string? ProcessName,
    bool IsSensitive,
    bool HasChildren);

/// <summary>Snapshot of one SAP element as the selector engine and the router see it (SPEC-PHASE6 §11.4).</summary>
public sealed class SapNode : INode
{
    public SapNode(SapElementInfo? info, SapHandle handle)
    {
        Info = info;
        Handle = handle;
    }

    public SapElementInfo? Info { get; }

    public SapHandle Handle { get; }

    public string Tech => SapDriver.TechName;

    public string Role => Info?.Role ?? "sap";

    public string Identity => Handle.Identity;

    public bool IsDriverRoot => Handle.IsDriverRoot;

    /// <summary>A window object: the entry root of its HWND (transparent in selectors).</summary>
    public bool IsEntryRoot => Handle.IsWindowObject;

    public NodeBounds? Bounds => Info?.Bounds;

    public bool IsOffscreen => Info?.IsOffscreen ?? false;

    public long NativeWindow => IsEntryRoot ? Handle.Window : 0;

    public string? GetAttribute(string key)
    {
        if (Info is not { } info)
        {
            return null;
        }

        return key.ToLowerInvariant() switch
        {
            SapVocabulary.Id => Handle.Kind == SapHandleKind.Component ? info.Id : null,
            SapVocabulary.Name => info.Name,
            SapVocabulary.Text => info.IsSensitive ? null : info.Text,
            SapVocabulary.Tooltip => info.Tooltip,
            SapVocabulary.Type => info.Type,
            SapVocabulary.SubType => info.SubType,
            SapVocabulary.IconName => info.IconName,
            SapVocabulary.Process => info.ProcessName,
            SapVocabulary.Row => Handle.Row >= 0 ? Handle.Row.ToString(CultureInfo.InvariantCulture) : null,
            SapVocabulary.Column => Handle.Column,
            _ => null,
        };
    }

    public override string ToString() => $"sap {Role} {Identity}";
}
