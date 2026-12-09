using System.Globalization;

namespace Uix.Tests.Shared.Sap;

/// <summary>An error of the fake SAP GUI with the HRESULT a real scripting call would fail with.</summary>
public sealed class SapFakeException(int hresult, string message) : Exception(message)
{
    /// <summary><c>DISP_E_EXCEPTION</c>: what SAP GUI answers for e.g. an unknown id in <c>FindById</c>.</summary>
    public const int DispException = unchecked((int)0x80020009);

    /// <summary><c>DISP_E_MEMBERNOTFOUND</c>.</summary>
    public const int MemberNotFound = unchecked((int)0x80020003);

    /// <summary><c>CO_E_OBJNOTCONNECTED</c>: a component that is no longer part of the screen.</summary>
    public const int NotConnected = unchecked((int)0x800401FD);

    public int HResult32 { get; } = hresult;
}

/// <summary>A collection object (<c>GuiComponentCollection</c>): <c>Count</c>, <c>Length</c>, <c>ElementAt(i)</c>, <c>Item(i)</c>.</summary>
public sealed class SapFakeCollection(IReadOnlyList<object> items, string type = "GuiComponentCollection")
{
    public IReadOnlyList<object> Items { get; } = items;

    public string Type { get; } = type;
}

/// <summary>
/// One object of the fake SAP GUI object model (S30, test only). The member names are those of the public SAP GUI Scripting API
/// (used as an interface reference only, SPEC-PHASE6 §11.1); the behaviour is our own. Shared by <c>FakeSapGuiApi</c> (unit tests, no
/// COM) and the SAP-like test COM app (<c>Uix.TestApp.Sap</c>, served through a self-implemented <c>IDispatch</c>).
/// </summary>
public sealed class SapFakeComponent
{
    private readonly List<SapFakeComponent> _children = [];

    public SapFakeComponent(SapFakeWorld world, string type, int typeAsNumber, string idPart)
    {
        World = world;
        Type = type;
        TypeAsNumber = typeAsNumber;
        IdPart = idPart;
    }

    public SapFakeWorld World { get; }

    public string Type { get; }

    public int TypeAsNumber { get; }

    /// <summary>The last segment of the id (<c>wnd[0]</c>, <c>usr</c>, <c>txtUIX-USER</c>).</summary>
    public string IdPart { get; }

    public SapFakeComponent? Parent { get; private set; }

    public IReadOnlyList<SapFakeComponent> Children => _children;

    public string Name { get; set; } = "";

    public string Text { get; set; } = "";

    public string Tooltip { get; set; } = "";

    public string DefaultTooltip { get; set; } = "";

    public string SubType { get; set; } = "";

    public string IconName { get; set; } = "";

    public bool Changeable { get; set; } = true;

    public bool Selected { get; set; }

    /// <summary>Position relative to its window's client origin (fake pixels before <see cref="SapFakeWorld.CoordinateScale"/>).</summary>
    public (int X, int Y, int W, int H) Rect { get; set; }

    /// <summary>Windows only: the native window handle (<c>Handle</c>).</summary>
    public long Handle { get; set; }

    /// <summary>Windows only: their screen rectangle in physical pixels (set by the test app from <c>GetWindowRect</c>).</summary>
    public Func<(int X, int Y, int W, int H)>? WindowRect { get; set; }

    // ---- Session / connection ----

    public bool Busy { get; set; }

    public string Program { get; set; } = "";

    public int ScreenNumber { get; set; }

    public bool DisabledByServer { get; set; }

    // ---- Combo box ----

    public string Key { get; set; } = "";

    /// <summary>Combo box entries (key → value).</summary>
    public List<(string Key, string Value)> Entries { get; } = [];

    // ---- Tables (GuiTableControl, GridView shell) ----

    public int RowCount { get; set; }

    public int VisibleRowCount { get; set; }

    /// <summary>First visible row: <c>FirstVisibleRow</c> of a grid, <c>VerticalScrollbar.Position</c> of a table control.</summary>
    public int FirstVisibleRow { get; set; }

    public List<string> Columns { get; } = [];

    /// <summary>Cell value by absolute row and technical column name.</summary>
    public Func<int, string, string>? CellValue { get; set; }

    /// <summary>Selected rows of a grid (<c>SelectedRows</c>, "0,3,5").</summary>
    public string SelectedRows { get; set; } = "";

    /// <summary>Current cell of a grid (<c>SetCurrentCell</c>).</summary>
    public (int Row, string Column) CurrentCell { get; set; } = (-1, "");

    /// <summary>A button press, a text change … (actions, S30b); returns after the "server round trip".</summary>
    public Action<SapFakeComponent, string>? OnAction { get; set; }

    /// <summary>Full id, e.g. <c>/app/con[0]/ses[0]/wnd[0]/usr/txtUIX-USER</c>.</summary>
    public string Id => Parent is null ? "/" + IdPart : Parent.Id + "/" + IdPart;

    public bool IsWindow => Type is "GuiMainWindow" or "GuiModalWindow";

    public bool IsContainer => _children.Count > 0 || Type is "GuiUserArea" or "GuiSimpleContainer" or "GuiScrollContainer" or "GuiToolbar"
        or "GuiMenubar" or "GuiMainWindow" or "GuiModalWindow" or "GuiTabStrip" or "GuiTab" or "GuiCustomControl" or "GuiContainerShell"
        or "GuiApplication" or "GuiConnection" or "GuiSession" or "GuiMenu";

    public SapFakeComponent Add(SapFakeComponent child)
    {
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    /// <summary>Gives <paramref name="child"/> this parent without listing it in <see cref="Children"/> (cells of a table control).</summary>
    public SapFakeComponent AttachHidden(SapFakeComponent child)
    {
        child.Parent = this;
        return child;
    }

    public void Remove(SapFakeComponent child)
    {
        _children.Remove(child);
        child.Parent = null;
    }

    public void ClearChildren()
    {
        foreach (var child in _children)
        {
            child.Parent = null;
        }

        _children.Clear();
    }

    /// <summary>The window this component belongs to (itself for windows).</summary>
    public SapFakeComponent? Window
    {
        get
        {
            for (var c = this; c is not null; c = c.Parent)
            {
                if (c.IsWindow)
                {
                    return c;
                }
            }

            return null;
        }
    }

    /// <summary>The session this component belongs to.</summary>
    public SapFakeComponent? Session
    {
        get
        {
            for (var c = this; c is not null; c = c.Parent)
            {
                if (c.Type == "GuiSession")
                {
                    return c;
                }
            }

            return null;
        }
    }

    /// <summary>Screen rectangle in the coordinates SAP would report (<c>ScreenLeft/Top</c>, <c>Width/Height</c>).</summary>
    public (int X, int Y, int W, int H) ScreenRect
    {
        get
        {
            var window = Window;
            var origin = window?.WindowRect?.Invoke() ?? (0, 0, 0, 0);
            var scale = World.CoordinateScale;
            if (IsWindow)
            {
                return ((int)Math.Round(origin.X / scale), (int)Math.Round(origin.Y / scale), (int)Math.Round(origin.W / scale), (int)Math.Round(origin.H / scale));
            }

            var baseX = window is null ? 0 : (int)Math.Round(origin.X / scale);
            var baseY = window is null ? 0 : (int)Math.Round(origin.Y / scale);
            return (baseX + Rect.X, baseY + Rect.Y, Rect.W, Rect.H);
        }
    }

    public override string ToString() => Id;
}

/// <summary>
/// The fake SAP GUI (S30): ROT object → <c>GuiApplication</c> → connection → session → windows with a known screen. Thread-safe
/// through one lock (the test app serves it on one STA, the unit tests from several lane threads). Records every member access and
/// the violations a driver must never cause (a password's <c>Text</c> read, any call into a busy session except <c>Busy</c>, a
/// forbidden member).
/// </summary>
public sealed class SapFakeWorld
{
    /// <summary>Members the driver may never touch (SPEC-PHASE6 §11.1, invariant 26); any access is a violation.</summary>
    public static readonly string[] ForbiddenMembers =
    [
        "StartTransaction", "EndTransaction", "SendCommand", "CreateSession", "CloseSession", "CloseConnection", "OpenConnection",
        "OpenConnectionByConnectionString", "LockSessionUI", "UnlockSessionUI", "TestToolMode", "Record", "RecordFile", "Utils",
    ];

    public const string MainProgram = "SAPLUIXTEST";

    private readonly Lock _gate = new();
    private readonly List<string> _violations = [];
    private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);
    private readonly List<string> _actions = [];

    public SapFakeWorld(string title = "Uix SAP TestApp")
    {
        Title = title;
        RotObject = new SapFakeComponent(this, "SapGuiAuto", 0, "rot");
        Application = new SapFakeComponent(this, "GuiApplication", 10, "app");
        Connection = Application.Add(new SapFakeComponent(this, "GuiConnection", 11, "con[0]") { Name = "con[0]", Text = "UIX test system" });
        Session = Connection.Add(new SapFakeComponent(this, "GuiSession", 12, "ses[0]") { Name = "ses[0]", Program = MainProgram, ScreenNumber = 100 });
        MainWindow = Session.Add(new SapFakeComponent(this, "GuiMainWindow", 21, "wnd[0]") { Name = "wnd[0]", Text = title, Rect = (0, 0, 800, 600) });
        BuildMainScreen();
    }

    public string Title { get; }

    /// <summary>SAP's coordinates = physical / scale (1 = SAP reports physical pixels; 1.5 = logical pixels on a 150 % display).</summary>
    public double CoordinateScale { get; set; } = 1;

    public SapFakeComponent RotObject { get; }

    public SapFakeComponent Application { get; }

    public SapFakeComponent Connection { get; }

    public SapFakeComponent Session { get; }

    public SapFakeComponent MainWindow { get; }

    public SapFakeComponent? ModalWindow { get; private set; }

    /// <summary>The secret of the password field (never readable through the model: <c>Text</c> answers it only to violations).</summary>
    public const string Secret = "s3cr3t-PW-4711";

    public Lock Gate => _gate;

    public IReadOnlyList<string> Violations
    {
        get
        {
            lock (_gate)
            {
                return [.. _violations];
            }
        }
    }

    /// <summary>Actions the fake carried out (S30b), e.g. <c>press wnd[0]/usr/btnUIX-SAVE</c>, <c>text … len=5</c> (never the text).</summary>
    public IReadOnlyList<string> Actions
    {
        get
        {
            lock (_gate)
            {
                return [.. _actions];
            }
        }
    }

    /// <summary>Accesses per member name.</summary>
    public IReadOnlyDictionary<string, int> Calls
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, int>(_calls);
            }
        }
    }

    public int TotalCalls
    {
        get
        {
            lock (_gate)
            {
                return _calls.Values.Sum();
            }
        }
    }

    /// <summary>A press of <c>btnUIX-SLOW</c> blocks this long (a server round trip, S30b).</summary>
    public int SlowActionMs { get; set; } = 3000;

    public event Action<string>? ActionCarriedOut;

    public void ResetCalls()
    {
        lock (_gate)
        {
            _calls.Clear();
        }
    }

    /// <summary>The relative id below the session, e.g. <c>wnd[0]/usr/txtUIX-USER</c>.</summary>
    public static string RelativeId(SapFakeComponent component)
    {
        var session = component.Session;
        return session is null || ReferenceEquals(session, component) ? component.Id : component.Id[(session.Id.Length + 1)..];
    }

    /// <summary>Finds a component by full id (<c>/app/…</c>) or by id relative to the session (<c>wnd[0]/…</c>).</summary>
    public SapFakeComponent? Find(string id)
    {
        var full = id.StartsWith('/') ? id : Session.Id + "/" + id;
        return Find(Application, full);
    }

    private static SapFakeComponent? Find(SapFakeComponent root, string id)
    {
        if (string.Equals(root.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        foreach (var child in root.Children)
        {
            if (id.StartsWith(child.Id, StringComparison.OrdinalIgnoreCase) && Find(child, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // ---- Scenario changes (test app stdin, unit tests) ----

    /// <summary>Switches the main window to the second screen (<c>200</c>) or back (<c>100</c>): same ids, other screen → stale.</summary>
    public void SwitchScreen(int screen)
    {
        lock (_gate)
        {
            MainWindow.ClearChildren();
            Session.ScreenNumber = screen;
            if (screen == 100)
            {
                BuildMainScreen();
            }
            else
            {
                BuildSecondScreen();
            }
        }
    }

    public SapFakeComponent OpenModal(long handle = 0, Func<(int X, int Y, int W, int H)>? rect = null)
    {
        lock (_gate)
        {
            ModalWindow = Session.Add(new SapFakeComponent(this, "GuiModalWindow", 22, "wnd[1]") { Name = "wnd[1]", Text = "Confirm", Handle = handle, WindowRect = rect, Rect = (0, 0, 300, 160) });
            var usr = ModalWindow.Add(new SapFakeComponent(this, "GuiUserArea", 74, "usr") { Name = "usr", Rect = (0, 30, 300, 90) });
            usr.Add(new SapFakeComponent(this, "GuiLabel", 30, "txtMESSAGE") { Name = "MESSAGE", Text = "Save changes?", Rect = (10, 40, 200, 20) });
            var tbar = ModalWindow.Add(new SapFakeComponent(this, "GuiToolbar", 101, "tbar[0]") { Name = "tbar[0]", Rect = (0, 120, 300, 30) });
            tbar.Add(new SapFakeComponent(this, "GuiButton", 40, "btn[0]") { Name = "btn[0]", Text = "Yes", Tooltip = "Yes (Enter)", Rect = (10, 125, 80, 22) });
            tbar.Add(new SapFakeComponent(this, "GuiButton", 40, "btn[12]") { Name = "btn[12]", Text = "No", Tooltip = "Cancel (F12)", Rect = (100, 125, 80, 22) });
            return ModalWindow;
        }
    }

    public void CloseModal()
    {
        lock (_gate)
        {
            if (ModalWindow is not null)
            {
                Session.Remove(ModalWindow);
                ModalWindow = null;
            }
        }
    }

    // ---- Member access (the scripting API as the fake implements it) ----

    /// <summary>Property read or parameterless method (<c>DISPATCH_PROPERTYGET | DISPATCH_METHOD</c>).</summary>
    public object? Get(object target, string member) => Call(target, member, []);

    /// <summary>A method call or a property read with arguments.</summary>
    public object? Call(object target, string member, IReadOnlyList<object?> args)
    {
        lock (_gate)
        {
            Count(member);
            CheckForbidden(member);
            if (target is SapFakeCollection collection)
            {
                return CollectionMember(collection, member, args);
            }

            if (target is SessionInfo info)
            {
                return member switch
                {
                    "Program" => info.Session.Program,
                    "ScreenNumber" => info.Session.ScreenNumber,
                    "Transaction" => "UIX1",
                    "SystemName" => "UIX",
                    "Type" => "GuiSessionInfo",
                    "TypeAsNumber" => 121,
                    _ => throw MemberNotFound(member),
                };
            }

            if (target is Scrollbar bar)
            {
                return member switch
                {
                    "Position" => bar.Table.FirstVisibleRow,
                    "Minimum" => 0,
                    "Maximum" => Math.Max(0, bar.Table.RowCount - 1),
                    "PageSize" => bar.Table.VisibleRowCount,
                    "Type" => "GuiScrollbar",
                    "TypeAsNumber" => 100,
                    _ => throw MemberNotFound(member),
                };
            }

            if (target is ComboEntry entry)
            {
                return member switch
                {
                    "Key" => entry.Key,
                    "Value" => entry.Value,
                    "Pos" => entry.Pos,
                    "Type" => "GuiComboBoxEntry",
                    "TypeAsNumber" => 37,
                    _ => throw MemberNotFound(member),
                };
            }

            if (target is Column column)
            {
                return member switch
                {
                    "Name" => column.Name,
                    "Title" => column.Name.ToLowerInvariant(),
                    "Type" => "GuiTableColumn",
                    "TypeAsNumber" => 81,
                    _ => throw MemberNotFound(member),
                };
            }

            var component = (SapFakeComponent)target;
            if (!IsAttached(component))
            {
                throw new SapFakeException(SapFakeException.NotConnected, "The component is no longer part of the screen.");
            }

            if (member != "Busy" && component.Session is { Busy: true } && component.Type != "GuiSession")
            {
                _violations.Add($"{member} on {component.Id} while the session is busy");
            }
            else if (member != "Busy" && component.Type == "GuiSession" && component.Busy)
            {
                _violations.Add($"{member} on the busy session");
            }

            return ComponentMember(component, member, args);
        }
    }

    /// <summary>Property write (<c>DISPATCH_PROPERTYPUT</c>, actions only).</summary>
    public void Put(object target, string member, object? value)
    {
        Action<SapFakeComponent, string>? callback;
        SapFakeComponent component;
        string action;
        lock (_gate)
        {
            Count(member);
            CheckForbidden(member);
            component = (SapFakeComponent)target;
            if (!IsAttached(component))
            {
                throw new SapFakeException(SapFakeException.NotConnected, "The component is no longer part of the screen.");
            }

            var relative = RelativeId(component);
            switch (member)
            {
                case "Text":
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    if (!component.Changeable)
                    {
                        throw new SapFakeException(SapFakeException.DispException, "The field is not changeable.");
                    }

                    component.Text = text;
                    action = $"text {relative} len={text.Length}";
                    break;
                case "Selected":
                    component.Selected = value is true;
                    if (component.Selected && component.Type == "GuiRadioButton" && component.Parent is { } group)
                    {
                        foreach (var sibling in group.Children.Where(c => c.Type == "GuiRadioButton" && c != component))
                        {
                            sibling.Selected = false;
                        }
                    }

                    action = $"selected {relative} {component.Selected}";
                    break;
                case "Key":
                    var key = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    var entry = component.Entries.FirstOrDefault(e => e.Key == key);
                    if (entry.Key is null)
                    {
                        throw new SapFakeException(SapFakeException.DispException, "Unknown key.");
                    }

                    component.Key = entry.Key;
                    component.Text = entry.Value;
                    action = $"key {relative} {key}";
                    break;
                case "SelectedRows":
                    component.SelectedRows = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    action = $"rows {relative} {component.SelectedRows}";
                    break;
                default:
                    throw MemberNotFound(member);
            }

            _actions.Add(action);
            callback = component.OnAction;
        }

        callback?.Invoke(component, action);
        ActionCarriedOut?.Invoke(action);
    }

    private void Count(string member) => _calls[member] = _calls.GetValueOrDefault(member) + 1;

    private void CheckForbidden(string member)
    {
        if (ForbiddenMembers.Contains(member, StringComparer.OrdinalIgnoreCase))
        {
            _violations.Add($"forbidden member {member}");
            throw MemberNotFound(member);
        }
    }

    private static SapFakeException MemberNotFound(string member) => new(SapFakeException.MemberNotFound, $"Unknown member {member}.");

    private static object? CollectionMember(SapFakeCollection collection, string member, IReadOnlyList<object?> args) => member switch
    {
        "Count" or "Length" => collection.Items.Count,
        "Type" => collection.Type,
        "TypeAsNumber" => collection.Type == "GuiCollection" ? 120 : 128,
        "ElementAt" or "Item" => Index(args) is var i && i >= 0 && i < collection.Items.Count
            ? collection.Items[i]
            : throw new SapFakeException(SapFakeException.DispException, "Index out of range."),
        _ => throw MemberNotFound(member),
    };

    private static int Index(IReadOnlyList<object?> args) => args.Count > 0 ? Convert.ToInt32(args[0], CultureInfo.InvariantCulture) : -1;

    private object? ComponentMember(SapFakeComponent c, string member, IReadOnlyList<object?> args)
    {
        switch (member)
        {
            case "Id":
                return c.Id;
            case "Type":
                return c.Type;
            case "TypeAsNumber":
                return c.TypeAsNumber;
            case "Name":
                return c.Name;
            case "Text":
                if (c.Type == "GuiPasswordField")
                {
                    _violations.Add($"Text of the password field {c.Id} was read");
                    return Secret;
                }

                return c.Text;
            case "Tooltip":
                return c.Tooltip;
            case "DefaultTooltip":
                return c.DefaultTooltip;
            case "Changeable":
                return c.Changeable;
            case "SelectedRows" when IsGrid(c):
                return c.SelectedRows;
            case "SubType" when c.Type == "GuiShell":
                return c.SubType;
            case "IconName":
                return c.IconName;
            case "Selected" when c.Type is "GuiCheckBox" or "GuiRadioButton" or "GuiTab":
                return c.Selected;
            case "Key" when c.Type == "GuiComboBox":
                return c.Key;
            case "Entries" when c.Type == "GuiComboBox":
                return new SapFakeCollection([.. c.Entries.Select((e, i) => (object)new ComboEntry(e.Key, e.Value, i + 1))], "GuiCollection");
            case "Value" when c.Type == "GuiComboBox":
                return c.Text;
            case "ScreenLeft":
                return c.ScreenRect.X;
            case "ScreenTop":
                return c.ScreenRect.Y;
            case "Width":
                return c.ScreenRect.W;
            case "Height":
                return c.ScreenRect.H;
            case "Handle" when c.IsWindow:
                return checked((int)c.Handle);
            case "Children" when c.IsContainer:
                return new SapFakeCollection(c.Type == "GuiShell" ? [] : [.. c.Children]);
            case "Connections" when c.Type == "GuiApplication":
            case "Sessions" when c.Type == "GuiConnection":
                return new SapFakeCollection([.. c.Children]);
            case "GetScriptingEngine" when c == RotObject:
                return Application;
            case "FindById" when c.Type is "GuiApplication" or "GuiSession" or "GuiMainWindow" or "GuiModalWindow" or "GuiUserArea":
                var id = Convert.ToString(args.Count > 0 ? args[0] : null, CultureInfo.InvariantCulture) ?? "";
                var full = id.StartsWith('/') ? id : c.Type == "GuiSession" ? c.Id + "/" + id : c.Id + "/" + id;
                return Find(Application, full) ?? throw new SapFakeException(SapFakeException.DispException, $"The control could not be found by id.");
            case "Busy" when c.Type == "GuiSession":
                return c.Busy;
            case "Info" when c.Type == "GuiSession":
                return new SessionInfo(c);
            case "ActiveWindow" when c.Type == "GuiSession":
                return c.Children.LastOrDefault(w => w.IsWindow);
            case "DisabledByServer" when c.Type == "GuiConnection":
                return c.DisabledByServer;
            case "Description" when c.Type == "GuiConnection":
                return c.Text;
            case "RowCount" when IsTable(c):
                return c.RowCount;
            case "VisibleRowCount" when IsTable(c):
                return c.VisibleRowCount;
            case "FirstVisibleRow" when IsGrid(c):
                return c.FirstVisibleRow;
            case "ColumnCount" when IsGrid(c):
                return c.Columns.Count;
            case "ColumnOrder" when IsGrid(c):
                return new SapFakeCollection([.. c.Columns], "GuiCollection");
            case "GetCellValue" when IsGrid(c):
                {
                    var row = Index(args);
                    var col = Convert.ToString(args.Count > 1 ? args[1] : null, CultureInfo.InvariantCulture) ?? "";
                    if (row < c.FirstVisibleRow || row >= c.FirstVisibleRow + c.VisibleRowCount)
                    {
                        _violations.Add($"GetCellValue of the unloaded row {row} of {c.Id}");
                    }

                    return c.CellValue?.Invoke(row, col) ?? "";
                }

            case "VerticalScrollbar" when c.Type == "GuiTableControl":
                return new Scrollbar(c);
            case "Columns" when c.Type == "GuiTableControl":
                return new SapFakeCollection([.. c.Columns.Select(n => (object)new Column(n))]);
            case "GetCell" when c.Type == "GuiTableControl":
                {
                    var visible = Index(args);
                    var col = args.Count > 1 ? Convert.ToInt32(args[1], CultureInfo.InvariantCulture) : -1;
                    if (visible < 0 || visible >= c.VisibleRowCount || col < 0 || col >= c.Columns.Count)
                    {
                        throw new SapFakeException(SapFakeException.DispException, "No such cell.");
                    }

                    var row = c.FirstVisibleRow + visible;
                    var cell = new SapFakeComponent(this, "GuiTextField", 31, $"txt{c.Columns[col]}[{col},{visible}]")
                    {
                        Name = c.Columns[col],
                        Text = c.CellValue?.Invoke(row, c.Columns[col]) ?? "",
                        Rect = (c.Rect.X + 5 + (col * 120), c.Rect.Y + 25 + (visible * 20), 115, 18),
                    };
                    return c.AttachHidden(cell);
                }

            case "SetFocus":
                return Act(c, $"focus {RelativeId(c)}");
            case "Press" when c.Type == "GuiButton":
                return Act(c, $"press {RelativeId(c)}");
            case "Select" when c.Type is "GuiTab" or "GuiRadioButton" or "GuiMenu":
                if (c.Type == "GuiTab" && c.Parent is { } strip)
                {
                    foreach (var tab in strip.Children)
                    {
                        tab.Selected = tab == c;
                    }
                }

                return Act(c, $"select {RelativeId(c)}");
            case "SendVKey" when c.IsWindow:
                return Act(c, $"vkey {RelativeId(c)} {Index(args)}");
            case "SetCurrentCell" when IsGrid(c):
                c.CurrentCell = (Index(args), Convert.ToString(args.Count > 1 ? args[1] : null, CultureInfo.InvariantCulture) ?? "");
                return Act(c, $"cell {RelativeId(c)} {c.CurrentCell.Row} {c.CurrentCell.Column}");
            default:
                throw MemberNotFound(member);
        }
    }

    private object? Act(SapFakeComponent component, string action)
    {
        _actions.Add(action);
        var callback = component.OnAction;
        var slow = component.IdPart == "btnUIX-SLOW";
        if (slow || callback is not null)
        {
            // Run the "server round trip" outside the lock, like SAP GUI: other calls into the model would wait on its STA anyway.
            _gate.Exit();
            try
            {
                if (slow)
                {
                    // A server round trip: the session reports Busy meanwhile (SPEC-PHASE6 §11.3), the GUI thread keeps answering.
                    component.Session!.Busy = true;
                    try
                    {
                        Thread.Sleep(SlowActionMs);
                    }
                    finally
                    {
                        component.Session!.Busy = false;
                    }
                }

                callback?.Invoke(component, action);
            }
            finally
            {
                _gate.Enter();
            }
        }

        ActionCarriedOut?.Invoke(action);
        return null;
    }

    /// <summary>Still part of the object tree (a screen change detaches whole subtrees, like SAP GUI's disconnected objects).</summary>
    private bool IsAttached(SapFakeComponent component)
    {
        for (var c = component; c is not null; c = c.Parent)
        {
            if (c == Application || c == RotObject)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsGrid(SapFakeComponent c) => c.Type == "GuiShell" && c.SubType == "GridView";

    private static bool IsTable(SapFakeComponent c) => c.Type == "GuiTableControl" || IsGrid(c);

    // ---- Screens ----

    private SapFakeComponent C(string type, int number, string idPart, string name = "", string text = "", (int, int, int, int) rect = default) =>
        new(this, type, number, idPart) { Name = name, Text = text, Rect = rect };

    private void BuildMainScreen()
    {
        var w = MainWindow;
        w.Add(C("GuiTitlebar", 102, "titl", "titl", Title, (0, 0, 800, 24)));
        var mbar = w.Add(C("GuiMenubar", 111, "mbar", "mbar", "", (0, 24, 800, 20)));
        mbar.Add(C("GuiMenu", 110, "menu[0]", "menu[0]", "System", (0, 24, 60, 20)));
        var tbar0 = w.Add(C("GuiToolbar", 101, "tbar[0]", "tbar[0]", "", (0, 44, 800, 26)));
        tbar0.Add(C("GuiOkCodeField", 35, "okcd", "okcd", "", (5, 47, 150, 20)));
        tbar0.Add(new SapFakeComponent(this, "GuiButton", 40, "btn[0]") { Name = "btn[0]", Tooltip = "Enter (Enter)", IconName = "B_OKAY", Rect = (160, 47, 22, 20) });
        tbar0.Add(new SapFakeComponent(this, "GuiButton", 40, "btn[3]") { Name = "btn[3]", Tooltip = "Back (F3)", IconName = "B_BACK", Rect = (185, 47, 22, 20) });
        var tbar1 = w.Add(C("GuiToolbar", 101, "tbar[1]", "tbar[1]", "", (0, 70, 800, 26)));
        tbar1.Add(new SapFakeComponent(this, "GuiButton", 40, "btn[8]") { Name = "btn[8]", Text = "Execute", Tooltip = "Execute (F8)", IconName = "B_EXEC", Rect = (5, 73, 80, 20) });

        var usr = w.Add(C("GuiUserArea", 74, "usr", "usr", "", (0, 96, 800, 470)));
        usr.Add(C("GuiLabel", 30, "lblUIX-USER", "UIX-USER", "User", (10, 100, 100, 20)));
        usr.Add(C("GuiTextField", 31, "txtUIX-USER", "UIX-USER", "alice", (120, 100, 150, 20)));
        usr.Add(C("GuiLabel", 30, "lblUIX-PASS", "UIX-PASS", "Password", (10, 125, 100, 20)));
        usr.Add(new SapFakeComponent(this, "GuiPasswordField", 33, "pwdUIX-PASS") { Name = "UIX-PASS", Text = Secret, Rect = (120, 125, 150, 20) });
        usr.Add(C("GuiLabel", 30, "lblUIX-PLANT", "UIX-PLANT", "Plant", (10, 150, 100, 20)));
        usr.Add(new SapFakeComponent(this, "GuiCTextField", 32, "ctxtUIX-PLANT") { Name = "UIX-PLANT", Text = "1000", Tooltip = "Plant (F4 help)", Rect = (120, 150, 80, 20) });
        usr.Add(new SapFakeComponent(this, "GuiTextField", 31, "txtUIX-DESC") { Name = "UIX-DESC", Text = "read only", Changeable = false, Rect = (300, 100, 200, 20) });
        usr.Add(new SapFakeComponent(this, "GuiCheckBox", 42, "chkUIX-FLAG") { Name = "UIX-FLAG", Text = "Test run", Selected = true, Rect = (10, 175, 150, 20) });
        usr.Add(new SapFakeComponent(this, "GuiRadioButton", 41, "radUIX-MODE1") { Name = "UIX-MODE1", Text = "Mode A", Selected = true, Rect = (10, 200, 100, 20) });
        usr.Add(new SapFakeComponent(this, "GuiRadioButton", 41, "radUIX-MODE2") { Name = "UIX-MODE2", Text = "Mode B", Rect = (120, 200, 100, 20) });
        var combo = usr.Add(new SapFakeComponent(this, "GuiComboBox", 34, "cmbUIX-LANG") { Name = "UIX-LANG", Key = "DE", Text = "German", Rect = (10, 225, 150, 20) });
        combo.Entries.AddRange([("DE", "German"), ("EN", "English"), ("FR", "French")]);
        usr.Add(new SapFakeComponent(this, "GuiButton", 40, "btnUIX-SAVE") { Name = "UIX-SAVE", Text = "Save", Tooltip = "Save the entry", Rect = (300, 175, 90, 22) });
        usr.Add(new SapFakeComponent(this, "GuiButton", 40, "btnUIX-SLOW") { Name = "UIX-SLOW", Text = "Slow", Tooltip = "Takes a server round trip", Rect = (400, 175, 90, 22) });
        // Two buttons without a name and with the same text: only the id tells them apart.
        usr.Add(C("GuiButton", 40, "btnHELP1", "", "Help", (300, 200, 90, 22)));
        usr.Add(C("GuiButton", 40, "btnHELP2", "", "Help", (400, 200, 90, 22)));

        var tabs = usr.Add(new SapFakeComponent(this, "GuiTabStrip", 90, "tabsUIX-TABS") { Name = "UIX-TABS", Rect = (10, 250, 480, 80) });
        var tab1 = tabs.Add(new SapFakeComponent(this, "GuiTab", 91, "tabpTAB1") { Name = "TAB1", Text = "General", Selected = true, Rect = (12, 252, 80, 20) });
        var sub = tab1.Add(C("GuiSimpleContainer", 71, "ssubSUB1", "SUB1", "", (12, 274, 470, 50)));
        sub.Add(C("GuiTextField", 31, "txtUIX-NOTE", "UIX-NOTE", "first note", (20, 280, 200, 20)));
        tabs.Add(new SapFakeComponent(this, "GuiTab", 91, "tabpTAB2") { Name = "TAB2", Text = "Items", Rect = (95, 252, 80, 20) });

        var table = usr.Add(new SapFakeComponent(this, "GuiTableControl", 80, "tblUIX-TABLE")
        {
            Name = "UIX-TABLE", RowCount = 50, VisibleRowCount = 5, FirstVisibleRow = 0, Rect = (500, 100, 260, 130),
            CellValue = (row, col) => col == "MATNR" ? $"M-{row:D4}" : $"Material {row}",
        });
        table.Columns.AddRange(["MATNR", "MAKTX"]);

        var custom = usr.Add(C("GuiCustomControl", 50, "cntlUIX-GRID", "UIX-GRID", "", (10, 340, 760, 220)));
        var container = custom.Add(C("GuiContainerShell", 51, "shellcont", "shellcont", "", (10, 340, 760, 220)));
        var grid = container.Add(new SapFakeComponent(this, "GuiShell", 122, "shell")
        {
            Name = "shell", SubType = "GridView", RowCount = 100, VisibleRowCount = 10, FirstVisibleRow = 0, Rect = (10, 340, 760, 220),
            CellValue = (row, col) => col switch { "MATNR" => $"G-{row:D4}", "MAKTX" => $"Grid row {row}", _ => (row * 3).ToString(CultureInfo.InvariantCulture) },
        });
        grid.Columns.AddRange(["MATNR", "MAKTX", "MENGE"]);

        w.Add(C("GuiStatusbar", 103, "sbar", "sbar", "Ready", (0, 570, 800, 24)));
    }

    private void BuildSecondScreen()
    {
        var w = MainWindow;
        w.Add(C("GuiTitlebar", 102, "titl", "titl", Title + " – details", (0, 0, 800, 24)));
        var tbar0 = w.Add(C("GuiToolbar", 101, "tbar[0]", "tbar[0]", "", (0, 44, 800, 26)));
        tbar0.Add(C("GuiOkCodeField", 35, "okcd", "okcd", "", (5, 47, 150, 20)));
        var usr = w.Add(C("GuiUserArea", 74, "usr", "usr", "", (0, 96, 800, 470)));
        usr.Add(C("GuiTextField", 31, "txtUIX-USER", "UIX-USER", "bob", (120, 100, 150, 20)));
        usr.Add(C("GuiButton", 40, "btnUIX-BACK", "UIX-BACK", "Back", (300, 100, 90, 22)));
        w.Add(C("GuiStatusbar", 103, "sbar", "sbar", "Details", (0, 570, 800, 24)));
    }

    /// <summary><c>Info</c> of a session (<c>GuiSessionInfo</c>).</summary>
    public sealed record SessionInfo(SapFakeComponent Session);

    /// <summary><c>VerticalScrollbar</c> of a table control.</summary>
    public sealed record Scrollbar(SapFakeComponent Table);

    /// <summary>A column of a table control (<c>GuiTableColumn</c>).</summary>
    public sealed record Column(string Name);

    /// <summary>One entry of a combo box (<c>GuiComboBoxEntry</c>).</summary>
    public sealed record ComboEntry(string Key, string Value, int Pos);
}
