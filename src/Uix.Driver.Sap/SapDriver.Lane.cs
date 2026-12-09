using System.Globalization;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Sap.Com;

namespace Uix.Driver.Sap;

/// <summary>Physical ↔ SAP coordinates of one window (SAP may report logical pixels; calibrated against <c>GetWindowRect</c>).</summary>
internal readonly record struct SapCalibration(double SapLeft, double SapTop, double ScaleX, double ScaleY, int PhysLeft, int PhysTop, NodeBounds? WindowBounds)
{
    public static SapCalibration Identity { get; } = new(0, 0, 1, 1, 0, 0, null);

    public NodeBounds? ToPhysical(long left, long top, long width, long height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var x1 = PhysLeft + ((left - SapLeft) * ScaleX);
        var y1 = PhysTop + ((top - SapTop) * ScaleY);
        var x2 = PhysLeft + ((left + width - SapLeft) * ScaleX);
        var y2 = PhysTop + ((top + height - SapTop) * ScaleY);
        var x = (int)Math.Floor(x1);
        var y = (int)Math.Floor(y1);
        return new NodeBounds(x, y, (int)Math.Ceiling(x2) - x, (int)Math.Ceiling(y2) - y);
    }

    public (double X, double Y) ToSap(int x, int y) => (SapLeft + ((x - PhysLeft) / ScaleX), SapTop + ((y - PhysTop) / ScaleY));
}

/// <summary>A SAP window of the lane's process: its session and HWND (references owned by the call).</summary>
internal sealed record SapWindowEntry(string SessionPath, string WindowId, long Hwnd, SapRef Window, SapRef Session, string Program, int Screen);

/// <summary>Shape of a table control or grid: what is loaded is read, nothing is scrolled (SPEC-PHASE6 §11.5).</summary>
internal sealed record SapTableShape(bool IsGrid, int RowCount, int FirstVisibleRow, int VisibleRowCount, IReadOnlyList<string> Columns)
{
    public bool IsLoaded(int row) => row >= FirstVisibleRow && row < FirstVisibleRow + VisibleRowCount && row < RowCount;
}

/// <summary>The SAP driver's work on its STA lanes (ARCHITECTURE §6.4): everything here runs on the lane of the SAP process.</summary>
public sealed partial class SapDriver
{
    private sealed partial class LaneCall(SapCall call, SapDriver driver, int processId)
    {
        private readonly Dictionary<long, SapCalibration> _calibrations = [];

        public SapCall Call { get; } = call;

        public int ProcessId { get; } = processId;

        public string? ProcessName { get; } = driver.ProcessName(processId);

        public SapOptions Options => driver.Options;

        private ISapWindowPlatform Platform => driver.Platform;

        // ---- Engine, sessions, windows ----

        /// <summary>The scripting engine of the lane's process (cached in the lane's context until the worker ends).</summary>
        public SapRef Application()
        {
            var context = Call.Context;
            if (!context.Application.IsNull)
            {
                return context.Application;
            }

            var engines = new List<(SapRef App, int Owner)>();
            foreach (var rot in Call.FindRotObjects(Options.RotNames))
            {
                try
                {
                    if (Call.Invoke(rot, SapMembers.GetScriptingEngine) is { Kind: SapValueKind.Object } engine)
                    {
                        engines.Add((engine.Object, OwnerOf(engine.Object)));
                    }
                }
                catch (SapComException)
                {
                    // a dead or foreign entry: skip it
                }
            }

            // The engine whose windows belong to this process; an engine without any window only if it is the only one.
            var match = engines.FirstOrDefault(e => e.Owner == ProcessId);
            if (match.App.IsNull && engines.Count == 1 && engines[0].Owner == 0)
            {
                match = engines[0];
            }

            if (match.App.IsNull)
            {
                throw new SapEngineNotFoundException(
                    $"No SAP GUI scripting engine for process {ProcessName ?? ProcessId.ToString(CultureInfo.InvariantCulture)} in the Running Object Table " +
                    "(is scripting enabled in the SAP GUI options?)");
            }

            context.Application = Call.Keep(match.App);
            return context.Application;
        }

        private int OwnerOf(SapRef application)
        {
            foreach (var connection in Children(application))
            {
                foreach (var session in Children(connection))
                {
                    if (Call.GetBool(session, SapMembers.Busy))
                    {
                        continue; // nothing but Busy is read from a busy session
                    }

                    foreach (var window in Children(session))
                    {
                        if (Call.GetInt(window, SapMembers.Handle) is var hwnd and not 0 && Platform.Describe(hwnd) is { } facts)
                        {
                            return facts.ProcessId;
                        }
                    }
                }
            }

            return 0;
        }

        /// <summary>The children of an object (owned by the call).</summary>
        public IEnumerable<SapRef> Children(SapRef parent, int max = int.MaxValue)
        {
            // A type without components may not even have the member (DISP_E_MEMBERNOTFOUND = no children).
            var collection = Call.TryGet(parent, SapMembers.Children) is { Kind: SapValueKind.Object } value ? value.Object : default;
            if (collection.IsNull)
            {
                yield break;
            }

            foreach (var item in Call.Items(collection, max))
            {
                if (item.Kind == SapValueKind.Object)
                {
                    yield return item.Object;
                }
            }
        }

        /// <summary>Every window of every readable session of the process; skipped parts are named.</summary>
        public List<SapWindowEntry> Windows(List<string>? skipped)
        {
            var result = new List<SapWindowEntry>();
            foreach (var connection in Children(Application()))
            {
                if (Call.GetBool(connection, SapMembers.DisabledByServer))
                {
                    skipped?.Add($"SAP GUI scripting is disabled by the server for connection {Call.GetString(connection, SapMembers.Id)} " +
                        "(profile parameter sapgui/user_scripting)");
                    continue;
                }

                var index = 0;
                foreach (var session in Children(connection))
                {
                    if (Call.GetBool(session, SapMembers.Busy))
                    {
                        // Nothing but Busy is read from a busy session (not even its id).
                        skipped?.Add($"SAP session {index.ToString(CultureInfo.InvariantCulture)} of connection {Call.GetString(connection, SapMembers.Id)} busy (server round trip)");
                        index++;
                        continue;
                    }

                    index++;
                    var sessionPath = Call.GetString(session, SapMembers.Id) ?? "";

                    var (program, screen) = Screen(session);
                    foreach (var window in Children(session))
                    {
                        if (!SapVocabulary.IsWindowType(Call.GetString(window, SapMembers.Type)))
                        {
                            continue;
                        }

                        var hwnd = Call.GetInt(window, SapMembers.Handle);
                        var id = Relative(sessionPath, Call.GetString(window, SapMembers.Id));
                        result.Add(new SapWindowEntry(sessionPath, id, hwnd, window, session, program, screen));
                    }
                }
            }

            return result;
        }

        public SapWindowEntry? WindowOf(long hwnd, List<string>? skipped) => Windows(skipped).FirstOrDefault(w => w.Hwnd == hwnd);

        public (string Program, int Screen) Screen(SapRef session)
        {
            var info = Call.GetObject(session, SapMembers.Info);
            return info.IsNull ? ("", 0) : (Call.GetString(info, SapMembers.Program) ?? "", (int)Call.GetInt(info, SapMembers.ScreenNumber));
        }

        /// <summary>The session of a handle, checked for Busy and for the screen the handle was read on.</summary>
        public SapRef Session(SapHandle handle)
        {
            var session = FindById(Application(), handle.SessionPath)
                ?? throw new ElementStaleException($"The SAP session {handle.SessionPath} was closed. Query the tree again.");
            if (Call.GetBool(session, SapMembers.Busy))
            {
                throw new SapBusyException($"SAP session {handle.SessionPath} busy (server round trip); try again when it has finished.");
            }

            var (program, screen) = Screen(session);
            if (!string.Equals(program, handle.Program, StringComparison.Ordinal) || screen != handle.Screen)
            {
                throw new ElementStaleException(
                    $"The SAP screen changed ({handle.Program}/{handle.Screen} → {program}/{screen}); the element belongs to the old screen. Query the tree again.");
            }

            return session;
        }

        /// <summary>The component of a handle (the table of a row or cell).</summary>
        public SapRef Resolve(SapHandle handle)
        {
            var session = Session(handle);
            return FindById(session, handle.Id) ?? throw new ElementStaleException($"The SAP element {handle.Id} no longer exists. Query the tree again.");
        }

        private SapRef? FindById(SapRef parent, string id)
        {
            try
            {
                return Call.Invoke(parent, SapMembers.FindById, SapValue.Of(id)) is { Kind: SapValueKind.Object } found ? found.Object : null;
            }
            catch (SapComException ex) when (!SapErrors.IsGone(ex.HResult32) && !SapErrors.IsBusy(ex.HResult32))
            {
                return null; // "The control could not be found by id"
            }
        }

        public static string Relative(string sessionPath, string? id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return "";
            }

            return sessionPath.Length > 0 && id.StartsWith(sessionPath + "/", StringComparison.OrdinalIgnoreCase) ? id[(sessionPath.Length + 1)..] : id;
        }

        // ---- Calibration ----

        public SapCalibration Calibration(long hwnd, SapRef window)
        {
            if (_calibrations.TryGetValue(hwnd, out var known))
            {
                return known;
            }

            var physical = hwnd == 0 ? null : Platform.WindowRect(hwnd);
            var sapLeft = Call.GetInt(window, SapMembers.ScreenLeft);
            var sapTop = Call.GetInt(window, SapMembers.ScreenTop);
            var sapWidth = Call.GetInt(window, SapMembers.Width);
            var sapHeight = Call.GetInt(window, SapMembers.Height);
            SapCalibration calibration;
            if (physical is not { } p || sapWidth <= 0 || sapHeight <= 0)
            {
                calibration = SapCalibration.Identity;
            }
            else
            {
                var scaleX = (double)p.Width / sapWidth;
                var scaleY = (double)p.Height / sapHeight;
                // SAP reports physical pixels (scale 1, offset 0) or logical ones of a DPI-unaware window; snap close values to 1.
                scaleX = Math.Abs(scaleX - 1) < 0.02 ? 1 : scaleX;
                scaleY = Math.Abs(scaleY - 1) < 0.02 ? 1 : scaleY;
                calibration = new SapCalibration(sapLeft, sapTop, scaleX, scaleY, p.X, p.Y, p);
            }

            _calibrations[hwnd] = calibration;
            return calibration;
        }

        // ---- Reading elements ----

        /// <summary>Type and sub-type (a shell's) of a component.</summary>
        public (string Type, string? SubType) TypeOf(SapRef component)
        {
            var type = Call.GetString(component, SapMembers.Type) ?? "";
            return (type, type == "GuiShell" ? Call.GetString(component, SapMembers.SubType) : null);
        }

        public SapNode Describe(SapRef component, SapHandle handle, SapCalibration calibration, (string Type, string? SubType)? known = null)
        {
            var (type, subType) = known ?? TypeOf(component);
            var typeNumber = SapVocabulary.RoleOf(type, subType, 0).StartsWith("type-", StringComparison.Ordinal) ? Call.GetInt(component, SapMembers.TypeAsNumber) : 0;
            var role = SapVocabulary.RoleOf(type, subType, typeNumber);
            var sensitive = SapVocabulary.IsSensitiveType(type);
            var bounds = Rect(component, calibration);
            var info = new SapElementInfo(
                role, type, typeNumber, handle.Id,
                NullIfEmpty(Call.GetString(component, SapMembers.Name)),
                sensitive ? null : Call.GetString(component, SapMembers.Text), // never a password field's text (invariant 19)
                NullIfEmpty(Call.GetString(component, SapMembers.Tooltip)),
                NullIfEmpty(subType),
                SapVocabulary.HasIcon(type) ? NullIfEmpty(Call.GetString(component, SapMembers.IconName)) : null,
                Call.GetBool(component, SapMembers.Changeable),
                SapVocabulary.HasSelected(type) ? Call.GetBool(component, SapMembers.Selected) : null,
                bounds,
                IsOffscreen(bounds, calibration),
                ProcessName,
                sensitive,
                SapVocabulary.IsContainerType(type) || SapVocabulary.IsGrid(type, subType) || SapVocabulary.IsTableControl(type));
            return new SapNode(info, handle);
        }

        public NodeBounds? Rect(SapRef component, SapCalibration calibration) => calibration.ToPhysical(
            Call.GetInt(component, SapMembers.ScreenLeft), Call.GetInt(component, SapMembers.ScreenTop),
            Call.GetInt(component, SapMembers.Width), Call.GetInt(component, SapMembers.Height));

        private static bool IsOffscreen(NodeBounds? bounds, SapCalibration calibration) =>
            bounds is not { } b || b.IsEmpty ||
            (calibration.WindowBounds is { } w && (b.Right <= w.Left || b.Left >= w.Right || b.Bottom <= w.Top || b.Top >= w.Bottom));

        public SapHandle HandleOf(SapWindowEntry window, string relativeId) =>
            new(SapHandleKind.Component, ProcessId, window.Hwnd, window.SessionPath, relativeId, window.Program, window.Screen);

        public SapHandle ChildHandle(SapHandle parent, SapRef child) =>
            parent with { Kind = SapHandleKind.Component, Id = Relative(parent.SessionPath, Call.GetString(child, SapMembers.Id)), Row = -1, Column = null };

        // ---- Tables (nothing is ever scrolled; only loaded rows are read) ----

        public SapTableShape Shape(SapRef table, string type, string? subType)
        {
            if (SapVocabulary.IsGrid(type, subType))
            {
                var columns = Call.GetObject(table, SapMembers.ColumnOrder);
                var names = columns.IsNull ? [] : Call.Items(columns, 256).Select(c => c.AsString() ?? "").ToArray();
                return new SapTableShape(true, (int)Call.GetInt(table, SapMembers.RowCount), (int)Call.GetInt(table, SapMembers.FirstVisibleRow),
                    (int)Call.GetInt(table, SapMembers.VisibleRowCount), names);
            }

            var scrollbar = Call.GetObject(table, SapMembers.VerticalScrollbar);
            var first = scrollbar.IsNull ? 0 : (int)Call.GetInt(scrollbar, SapMembers.Position);
            var columnObjects = Call.GetObject(table, SapMembers.Columns);
            var columnNames = columnObjects.IsNull
                ? []
                : Call.Items(columnObjects, 256).Select(c => c.Kind == SapValueKind.Object ? Call.GetString(c.Object, SapMembers.Name) ?? "" : "").ToArray();
            return new SapTableShape(false, (int)Call.GetInt(table, SapMembers.RowCount), first, (int)Call.GetInt(table, SapMembers.VisibleRowCount), columnNames);
        }

        /// <summary>Virtual rows of a table (at most <see cref="SapOptions.MaxTableRows"/>); rows that are not loaded are offscreen.</summary>
        public List<SapNode> Rows(SapRef table, SapHandle tableHandle, SapTableShape shape, SapCalibration calibration, NodeBounds? tableBounds)
        {
            var rows = new List<SapNode>();
            var count = Math.Min(shape.RowCount, Options.MaxTableRows);
            for (var row = 0; row < count; row++)
            {
                rows.Add(Row(table, tableHandle.RowOf(row), shape, calibration, tableBounds));
            }

            return rows;
        }

        public SapNode Row(SapRef table, SapHandle rowHandle, SapTableShape shape, SapCalibration calibration, NodeBounds? tableBounds)
        {
            var loaded = shape.IsLoaded(rowHandle.Row);
            NodeBounds? bounds = null;
            if (loaded && !shape.IsGrid && shape.Columns.Count > 0)
            {
                var first = CellBounds(table, shape, rowHandle.Row, 0, calibration);
                var last = CellBounds(table, shape, rowHandle.Row, shape.Columns.Count - 1, calibration);
                bounds = first is { } a && last is { } b ? Union(a, b) : first ?? last;
            }

            var info = new SapElementInfo(SapVocabulary.RowRole, "", 0, rowHandle.Id, null, null, null, null, null, false, null, bounds,
                !loaded || (bounds is null && tableBounds is null), ProcessName, false, loaded);
            return new SapNode(info, rowHandle);
        }

        /// <summary>Cells of a loaded row (none for a row that is not loaded: reading it could make SAP GUI load it).</summary>
        public List<SapNode> Cells(SapRef table, SapHandle rowHandle, SapTableShape shape, SapCalibration calibration)
        {
            var cells = new List<SapNode>();
            if (!shape.IsLoaded(rowHandle.Row))
            {
                return cells;
            }

            for (var column = 0; column < shape.Columns.Count; column++)
            {
                cells.Add(Cell(table, rowHandle.CellOf(rowHandle.Row, shape.Columns[column]), shape, calibration));
            }

            return cells;
        }

        public SapNode Cell(SapRef table, SapHandle cellHandle, SapTableShape shape, SapCalibration calibration)
        {
            var column = cellHandle.Column ?? "";
            var index = IndexOf(shape.Columns, column);
            if (index < 0 || cellHandle.Row >= shape.RowCount)
            {
                throw new ElementStaleException($"The SAP table cell {cellHandle.Row}/{column} no longer exists. Query the tree again.");
            }

            if (!shape.IsLoaded(cellHandle.Row))
            {
                return new SapNode(new SapElementInfo(SapVocabulary.CellRole, "", 0, cellHandle.Id, column, null, null, null, null, false, null, null, true, ProcessName, false, false), cellHandle);
            }

            if (shape.IsGrid)
            {
                var value = Call.Invoke(table, SapMembers.GetCellValue, SapValue.Of(cellHandle.Row), SapValue.Of(column)).AsString();
                return new SapNode(new SapElementInfo(SapVocabulary.CellRole, "", 0, cellHandle.Id, column, value, null, null, null, false, null, null, false, ProcessName, false, false), cellHandle);
            }

            var cell = TableCell(table, shape, cellHandle.Row, index);
            var type = Call.GetString(cell, SapMembers.Type) ?? "";
            var sensitive = SapVocabulary.IsSensitiveType(type);
            var bounds = Rect(cell, calibration);
            var info = new SapElementInfo(SapVocabulary.CellRole, type, 0, cellHandle.Id, column,
                sensitive ? null : Call.GetString(cell, SapMembers.Text), NullIfEmpty(Call.GetString(cell, SapMembers.Tooltip)), null, null,
                Call.GetBool(cell, SapMembers.Changeable), null, bounds, IsOffscreen(bounds, calibration), ProcessName, sensitive, false);
            Call.Release(cell);
            return new SapNode(info, cellHandle);
        }

        /// <summary>The component of a loaded table-control cell (owned by the call); its row index is relative to the visible area.</summary>
        public SapRef TableCell(SapRef table, SapTableShape shape, int row, int column) =>
            Call.Invoke(table, SapMembers.GetCell, SapValue.Of(row - shape.FirstVisibleRow), SapValue.Of(column)) is { Kind: SapValueKind.Object } cell
                ? cell.Object
                : throw new ElementStaleException($"The SAP table cell {row}/{column} is not available. Query the tree again.");

        private NodeBounds? CellBounds(SapRef table, SapTableShape shape, int row, int column, SapCalibration calibration)
        {
            var cell = TableCell(table, shape, row, column);
            var bounds = Rect(cell, calibration);
            Call.Release(cell);
            return bounds;
        }

        public string NotLoadedNote(SapNode table, SapTableShape shape) =>
            $"rows outside {shape.FirstVisibleRow}–{shape.FirstVisibleRow + shape.VisibleRowCount - 1} of {table.Role} {table.Handle.Id} are not loaded " +
            "(sap never scrolls; they are offscreen without cells)";

        // ---- Tree ----

        /// <summary>The children of a node: components, virtual rows of a table, cells of a loaded row.</summary>
        public List<SapNode> ChildrenOf(SapHandle handle, SapCalibration calibration)
        {
            var component = Resolve(handle);
            switch (handle.Kind)
            {
                case SapHandleKind.Row:
                    {
                        var (type, subType) = TypeOf(component);
                        return Cells(component, handle, Shape(component, type, subType), calibration);
                    }

                case SapHandleKind.Cell:
                    return [];
                default:
                    return ComponentChildren(component, handle, calibration, null);
            }
        }

        public List<SapNode> ComponentChildren(SapRef component, SapHandle handle, SapCalibration calibration, (string Type, string? SubType)? known)
        {
            var (type, subType) = known ?? TypeOf(component);
            if (SapVocabulary.IsGrid(type, subType) || SapVocabulary.IsTableControl(type))
            {
                return Rows(component, handle, Shape(component, type, subType), calibration, Rect(component, calibration));
            }

            var result = new List<SapNode>();
            if (!SapVocabulary.IsContainerType(type))
            {
                return result;
            }

            foreach (var child in Children(component))
            {
                result.Add(Describe(child, ChildHandle(handle, child), calibration));
                Call.Release(child);
            }

            return result;
        }

        public SapNode DescribeHandle(SapHandle handle, SapCalibration calibration)
        {
            var component = Resolve(handle);
            if (handle.Kind == SapHandleKind.Component)
            {
                return Describe(component, handle, calibration);
            }

            var (type, subType) = TypeOf(component);
            var shape = Shape(component, type, subType);
            if (handle.Row < 0 || handle.Row >= shape.RowCount)
            {
                throw new ElementStaleException($"The SAP table row {handle.Row} no longer exists. Query the tree again.");
            }

            return handle.Kind == SapHandleKind.Row
                ? Row(component, handle, shape, calibration, Rect(component, calibration))
                : Cell(component, handle, shape, calibration);
        }

        /// <summary>The window entry and calibration of a handle's window.</summary>
        public (SapWindowEntry Window, SapCalibration Calibration) WindowContext(SapHandle handle)
        {
            var windowId = handle.Id.Split('/')[0];
            var session = Session(handle);
            var window = FindById(session, windowId) ?? throw new ElementStaleException($"The SAP window {windowId} was closed. Query the tree again.");
            var entry = new SapWindowEntry(handle.SessionPath, windowId, handle.Window, window, session, handle.Program, handle.Screen);
            return (entry, Calibration(handle.Window, window));
        }

        /// <summary>Path from the window object (entry root) down to the element.</summary>
        public List<SapNode> PathOf(SapHandle handle, SapCalibration calibration)
        {
            var session = Session(handle);
            var parts = handle.Id.Split('/');
            var result = new List<SapNode>(parts.Length + 2);
            for (var i = 1; i <= parts.Length; i++)
            {
                var id = string.Join('/', parts.Take(i));
                var component = FindById(session, id) ?? throw new ElementStaleException($"The SAP element {id} no longer exists. Query the tree again.");
                result.Add(Describe(component, handle with { Kind = SapHandleKind.Component, Id = id, Row = -1, Column = null }, calibration));
                Call.Release(component);
            }

            if (handle.Kind is SapHandleKind.Row or SapHandleKind.Cell)
            {
                result.Add(DescribeHandle(handle.RowOf(handle.Row), calibration));
                if (handle.Kind == SapHandleKind.Cell)
                {
                    result.Add(DescribeHandle(handle, calibration));
                }
            }

            return result;
        }

        // ---- Searches ----

        /// <summary>
        /// Candidates for a segment below a node (document order; containers = index of the nearest enclosing candidate). Only elements
        /// whose role can match are read completely; the rest costs one <c>Type</c> read on the way down.
        /// </summary>
        public FindResult Find(SapHandle context, Segment segment, Combinator combinator, SapCalibration calibration)
        {
            var candidates = new List<INode>();
            var containers = new List<int>();
            var skipped = new List<string>();
            var visited = 0;
            var component = Resolve(context);
            var wantsTableParts = segment.Role is Segment.AnyRole or SapVocabulary.RowRole or SapVocabulary.CellRole;

            if (context.Kind == SapHandleKind.Row)
            {
                var (type, subType) = TypeOf(component);
                foreach (var cell in Cells(component, context, Shape(component, type, subType), calibration))
                {
                    Add(cell, -1);
                }

                return new FindResult(candidates, skipped, containers);
            }

            if (context.Kind == SapHandleKind.Cell)
            {
                return FindResult.Empty;
            }

            Walk(component, context, -1, 0, null);
            return new FindResult(candidates, skipped, containers);

            bool Matches(string role) => segment.Role == Segment.AnyRole || string.Equals(segment.Role, role, StringComparison.OrdinalIgnoreCase);

            int Add(SapNode node, int container)
            {
                candidates.Add(node);
                containers.Add(container);
                return candidates.Count - 1;
            }

            void Walk(SapRef parent, SapHandle parentHandle, int container, int depth, (string Type, string? SubType)? parentType)
            {
                Call.CancellationToken.ThrowIfCancellationRequested();
                var (type, subType) = parentType ?? TypeOf(parent);
                if (SapVocabulary.IsGrid(type, subType) || SapVocabulary.IsTableControl(type))
                {
                    var shape = Shape(parent, type, subType);
                    var tableBounds = Rect(parent, calibration);
                    if (wantsTableParts && shape.RowCount > 0 && (shape.FirstVisibleRow > 0 || shape.VisibleRowCount < shape.RowCount))
                    {
                        skipped.Add(NotLoadedNote(Describe(parent, parentHandle, calibration, (type, subType)), shape));
                    }

                    var count = Math.Min(shape.RowCount, Options.MaxTableRows);
                    for (var row = 0; row < count; row++)
                    {
                        var rowHandle = parentHandle.RowOf(row);
                        var rowIndex = container;
                        if (Matches(SapVocabulary.RowRole) || segment.Role == SapVocabulary.CellRole)
                        {
                            var rowNode = Row(parent, rowHandle, shape, calibration, tableBounds);
                            if (Matches(SapVocabulary.RowRole))
                            {
                                rowIndex = Add(rowNode, container);
                            }
                        }

                        if (combinator == Combinator.Descendant && (Matches(SapVocabulary.CellRole)) && shape.IsLoaded(row))
                        {
                            foreach (var cell in Cells(parent, rowHandle, shape, calibration))
                            {
                                Add(cell, rowIndex);
                            }
                        }
                    }

                    return;
                }

                if (!SapVocabulary.IsContainerType(type))
                {
                    return;
                }

                if (depth >= Options.MaxDepth)
                {
                    skipped.Add($"SAP elements below {parentHandle.Id} deeper than {Options.MaxDepth} levels");
                    return;
                }

                foreach (var child in Children(parent))
                {
                    if (++visited > Options.MaxNodes)
                    {
                        skipped.Add($"more than {Options.MaxNodes} SAP elements below {context.Id}");
                        Call.Release(child);
                        return;
                    }

                    var childType = TypeOf(child);
                    var childHandle = ChildHandle(parentHandle, child);
                    var role = SapVocabulary.RoleOf(childType.Type, childType.SubType, 0);
                    var index = container;
                    if (Matches(role) || role.StartsWith("type-", StringComparison.Ordinal))
                    {
                        var node = Describe(child, childHandle, calibration, childType);
                        if (Matches(node.Role))
                        {
                            index = Add(node, container);
                        }
                    }

                    if (combinator == Combinator.Descendant)
                    {
                        Walk(child, childHandle, index, depth + 1, childType);
                    }

                    Call.Release(child);
                }
            }
        }

        /// <summary>The element at a physical point below a window: descent by rectangles, into loaded table cells.</summary>
        public SapNode HitTest(SapWindowEntry window, int x, int y)
        {
            var calibration = Calibration(window.Hwnd, window.Window);
            var (sx, sy) = calibration.ToSap(x, y);
            var current = window.Window;
            var handle = HandleOf(window, window.WindowId);
            (string Type, string? SubType) currentType = TypeOf(current);
            for (var depth = 0; depth < Options.MaxDepth; depth++)
            {
                if (SapVocabulary.IsGrid(currentType.Type, currentType.SubType) || SapVocabulary.IsTableControl(currentType.Type))
                {
                    var shape = Shape(current, currentType.Type, currentType.SubType);
                    if (!shape.IsGrid)
                    {
                        for (var row = shape.FirstVisibleRow; row < Math.Min(shape.RowCount, shape.FirstVisibleRow + shape.VisibleRowCount); row++)
                        {
                            for (var column = 0; column < shape.Columns.Count; column++)
                            {
                                var cell = TableCell(current, shape, row, column);
                                var contains = Contains(cell, sx, sy);
                                Call.Release(cell);
                                if (contains)
                                {
                                    return Cell(current, handle.CellOf(row, shape.Columns[column]), shape, calibration);
                                }
                            }
                        }
                    }

                    break; // grid cells have no rectangles: the grid itself
                }

                if (!SapVocabulary.IsContainerType(currentType.Type))
                {
                    break;
                }

                // The smallest child that contains the point; a container whose own rectangle does not (a tab: only its
                // header) is looked through to its children (the tab's page).
                var (best, via) = SmallestAt(current, sx, sy, lookThrough: true);
                if (best.IsNull)
                {
                    break;
                }

                if (!via.IsNull)
                {
                    handle = ChildHandle(handle, via);
                }

                handle = ChildHandle(handle, best);
                current = best;
                currentType = TypeOf(best);
            }

            return Describe(current, handle, calibration, currentType);
        }

        private (SapRef Best, SapRef Via) SmallestAt(SapRef parent, double x, double y, bool lookThrough)
        {
            SapRef best = default;
            SapRef via = default;
            var bestArea = long.MaxValue;
            var containers = new List<SapRef>();
            foreach (var child in Children(parent))
            {
                var width = Call.GetInt(child, SapMembers.Width);
                var height = Call.GetInt(child, SapMembers.Height);
                var left = Call.GetInt(child, SapMembers.ScreenLeft);
                var top = Call.GetInt(child, SapMembers.ScreenTop);
                if (width > 0 && height > 0 && x >= left && x < left + width && y >= top && y < top + height)
                {
                    if (width * height <= bestArea)
                    {
                        best = child;
                        bestArea = width * height;
                    }
                }
                else if (lookThrough && SapVocabulary.IsContainerType(TypeOf(child).Type))
                {
                    containers.Add(child);
                }
            }

            if (best.IsNull)
            {
                foreach (var container in containers)
                {
                    var (inner, _) = SmallestAt(container, x, y, lookThrough: false);
                    if (!inner.IsNull)
                    {
                        return (inner, container);
                    }
                }
            }

            return (best, via);
        }

        private bool Contains(SapRef component, double x, double y)
        {
            var left = Call.GetInt(component, SapMembers.ScreenLeft);
            var top = Call.GetInt(component, SapMembers.ScreenTop);
            return x >= left && y >= top && x < left + Call.GetInt(component, SapMembers.Width) && y < top + Call.GetInt(component, SapMembers.Height);
        }

        // ---- Properties ----

        public List<SapProperty> Properties(SapHandle handle, SapCalibration calibration)
        {
            var node = DescribeHandle(handle, calibration);
            var info = node.Info!;
            var list = new List<SapProperty>
            {
                new("Tech", TechName, SapPropertyKind.String),
                new("Role", info.Role, SapPropertyKind.String),
                new("Type", info.Type, SapPropertyKind.String),
            };
            if (info.TypeAsNumber != 0)
            {
                list.Add(new("TypeAsNumber", info.TypeAsNumber.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
            }

            if (handle.Kind == SapHandleKind.Component)
            {
                list.Add(new("Id", handle.Id, SapPropertyKind.String));
            }
            else
            {
                list.Add(new("Table", handle.Id, SapPropertyKind.String));
                list.Add(new("Row", handle.Row.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
                if (handle.Column is not null)
                {
                    list.Add(new("Column", handle.Column, SapPropertyKind.String));
                }
            }

            list.Add(new("Name", info.Name, SapPropertyKind.String));
            list.Add(info.IsSensitive ? new("Text", "(hidden: password field)", SapPropertyKind.String) : new("Text", info.Text, SapPropertyKind.String));
            list.Add(new("Tooltip", info.Tooltip, SapPropertyKind.String));
            if (info.SubType is not null)
            {
                list.Add(new("SubType", info.SubType, SapPropertyKind.String));
            }

            if (info.IconName is not null)
            {
                list.Add(new("IconName", info.IconName, SapPropertyKind.String));
            }

            list.Add(new("Changeable", info.Changeable ? "true" : "false", SapPropertyKind.Bool));
            if (info.Selected is { } selected)
            {
                list.Add(new("Selected", selected ? "true" : "false", SapPropertyKind.Bool));
            }

            list.Add(new("IsPassword", info.IsSensitive ? "true" : "false", SapPropertyKind.Bool));
            if (handle.Kind == SapHandleKind.Component && (info.Role is SapVocabulary.GridRole or SapVocabulary.TableRole))
            {
                var table = Resolve(handle);
                var shape = Shape(table, info.Type, info.SubType);
                list.Add(new("RowCount", shape.RowCount.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
                list.Add(new("FirstVisibleRow", shape.FirstVisibleRow.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
                list.Add(new("VisibleRowCount", shape.VisibleRowCount.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
                list.Add(new("Columns", string.Join(", ", shape.Columns), SapPropertyKind.String));
            }

            list.Add(new("Session", handle.SessionPath, SapPropertyKind.String));
            list.Add(new("Program", handle.Program, SapPropertyKind.String));
            list.Add(new("ScreenNumber", handle.Screen.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
            list.Add(new("Process", info.ProcessName, SapPropertyKind.String));
            list.Add(new("ProcessId", ProcessId.ToString(CultureInfo.InvariantCulture), SapPropertyKind.Int));
            if (info.Bounds is { } b)
            {
                list.Add(new("BoundingRectangle", $"{b.X},{b.Y},{b.Width},{b.Height}", SapPropertyKind.Rect));
            }

            list.Add(new("IsOffscreen", info.IsOffscreen ? "true" : "false", SapPropertyKind.Bool));
            return list;
        }

        // ---- Snapshot (one call for a whole subtree) ----

        public SapSubtree Subtree(SapHandle handle, SapCalibration calibration, bool includeOffscreen, int maxNodes)
        {
            var root = new SapSubtreeNode(DescribeHandle(handle, calibration));
            var count = 1;
            var incomplete = false;
            Expand(root, 0);
            return new SapSubtree(root, incomplete);

            void Expand(SapSubtreeNode node, int depth)
            {
                if (node.Node.Info is not { HasChildren: true } || depth >= Options.MaxDepth)
                {
                    return;
                }

                List<SapNode> children;
                try
                {
                    children = node.Node.Handle.Kind == SapHandleKind.Component
                        ? ComponentChildrenOf(node.Node)
                        : node.Node.Handle.Kind == SapHandleKind.Row ? ChildrenOf(node.Node.Handle, calibration) : [];
                }
                catch (ElementStaleException) when (depth > 0)
                {
                    return;
                }

                foreach (var child in children.Where(c => includeOffscreen || !c.IsOffscreen))
                {
                    if (count >= maxNodes)
                    {
                        incomplete = true;
                        return;
                    }

                    count++;
                    var childNode = new SapSubtreeNode(child);
                    node.Children.Add(childNode);
                    Expand(childNode, depth + 1);
                }
            }

            List<SapNode> ComponentChildrenOf(SapNode node)
            {
                var component = Resolve(node.Handle);
                var children = ComponentChildren(component, node.Handle, calibration, (node.Info!.Type, node.Info.SubType));
                Call.Release(component);
                return children;
            }
        }

        private static int IndexOf(IReadOnlyList<string> columns, string column)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (string.Equals(columns[i], column, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private static NodeBounds Union(NodeBounds a, NodeBounds b)
        {
            var left = Math.Min(a.X, b.X);
            var top = Math.Min(a.Y, b.Y);
            return new NodeBounds(left, top, (int)(Math.Max(a.Right, b.Right) - left), (int)(Math.Max(a.Bottom, b.Bottom) - top));
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }
}

/// <summary>No scripting engine for a process in the ROT (scripting off, SAP GUI without the engine registered).</summary>
public sealed class SapEngineNotFoundException(string message) : Exception(message);

/// <summary>A subtree read in one call (snapshots).</summary>
public sealed record SapSubtree(SapSubtreeNode Root, bool Incomplete);

public sealed class SapSubtreeNode(SapNode node)
{
    public SapNode Node { get; } = node;

    public List<SapSubtreeNode> Children { get; } = [];
}
