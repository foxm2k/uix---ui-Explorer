using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Core.Selectors;

namespace Uix.Tests.Shared;

/// <summary>In-memory element for engine tests. Attribute keys are canonical (lower case, like the UIA driver).</summary>
public sealed class FakeNode : INode
{
    private static int s_next;
    private readonly Dictionary<string, string> _attributes = new(StringComparer.Ordinal);
    private readonly List<FakeNode> _children = [];

    public FakeNode(string role, params (string Key, string Value)[] attributes)
    {
        Role = role;
        Identity = $"fake:{Interlocked.Increment(ref s_next)}";
        foreach (var (key, value) in attributes)
        {
            _attributes[key] = value;
        }
    }

    public string Tech { get; init; } = "uia";

    public string Role { get; }

    public string Identity { get; }

    public FakeNode? Parent { get; private set; }

    public IReadOnlyList<FakeNode> Children => _children;

    /// <summary>Free payload for tests (e.g. the protocol <c>NodeSummary</c> of the daemon fakes).</summary>
    public object? Tag { get; set; }

    public string? GetAttribute(string key) => _attributes.GetValueOrDefault(key);

    /// <summary>Snapshot rectangle (physical pixels); <c>null</c> = none (S12a anchors).</summary>
    public NodeBounds? Bounds { get; set; }

    public bool IsOffscreen { get; set; }

    /// <summary>Sets <see cref="Bounds"/> fluently.</summary>
    public FakeNode At(int x, int y, int width, int height)
    {
        Bounds = new NodeBounds(x, y, width, height);
        return this;
    }

    public FakeNode Add(params FakeNode[] children)
    {
        foreach (var child in children)
        {
            child.Parent = this;
            _children.Add(child);
        }

        return this;
    }

    /// <summary>Pre-order (document order), excluding this node.</summary>
    public IEnumerable<FakeNode> Descendants()
    {
        foreach (var child in _children)
        {
            yield return child;
            foreach (var descendant in child.Descendants())
            {
                yield return descendant;
            }
        }
    }

    public FakeNode ByAid(string aid) => Descendants().Single(n => n.GetAttribute("aid") == aid);

    public FakeNode ByName(string name) => Descendants().First(n => n.GetAttribute("name") == name);

    public override string ToString() => $"{Role} {string.Join(" ", _attributes.Select(a => $"{a.Key}={a.Value}"))}";
}

/// <summary>Driver over a <see cref="FakeNode"/> tree. Returns all children/descendants unfiltered (a valid superset).</summary>
public sealed class FakeDriver(FakeNode root, string tech = "uia", DriverVocabulary? vocabulary = null, GeneratorProfile? generation = null) : IDriver
{
    /// <summary>Like the UIA profile, without the UWP frame rule (that one lives in the UIA driver and is tested there).</summary>
    public static GeneratorProfile UiaLikeGeneration { get; } = new()
    {
        TargetKeys = ["aid", "name", "labeledby", "class"],
        AnchorBaseKeys = ["process"],
        AnchorKeys = ["aid", "class", "name"],
        LabelRoles = ["text"],
        LabelKeys = ["aid", "name"],
    };

    public static DriverVocabulary UiaLikeVocabulary { get; } = new(
        ["window", "pane", "button", "edit", "document", "text", "list", "listitem", "tree", "treeitem", "checkbox", "group", "menu", "menuitem", "image"],
        ["aid", "name", "labeledby", "class", "fw", "process"],
        caseInsensitive: true);

    public string Tech { get; } = tech;

    public DriverVocabulary Vocabulary { get; } = vocabulary ?? UiaLikeVocabulary;

    public GeneratorProfile Generation { get; } = generation ?? UiaLikeGeneration;

    /// <summary>Number of <see cref="FindAsync"/> calls (generator efficiency).</summary>
    public int FindCount => FindCalls.Count;

    /// <summary>Thrown by <see cref="GetPathAsync"/> for matching nodes (e.g. a vanished element).</summary>
    public Func<INode, Exception?>? PathFailure { get; set; }

    public ValueTask<IReadOnlyList<INode>> GetPathAsync(INode node, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _pathCount);
        if (PathFailure?.Invoke(node) is { } failure)
        {
            return ValueTask.FromException<IReadOnlyList<INode>>(failure);
        }

        var path = new List<INode>();
        for (var current = (FakeNode?)node; current is not null; current = current.Parent)
        {
            path.Add(current);
        }

        path.Reverse();
        return ValueTask.FromResult<IReadOnlyList<INode>>(path);
    }

    public FakeNode Root { get; } = root;

    public ConcurrentQueue<(INode Context, Segment Segment, Combinator Combinator)> FindCalls { get; } = new();

    /// <summary>Runs before every <see cref="FindAsync"/> (inject delays or failures).</summary>
    public Func<INode, CancellationToken, Task>? BeforeFind { get; set; }

    /// <summary>Report the nesting of <c>&gt;&gt;</c> candidates (<see cref="FindResult.Containers"/>), like the UIA driver.</summary>
    public bool ReportNesting { get; set; } = true;

    /// <summary>Number of <see cref="GetPathAsync"/> calls.</summary>
    public int PathCount => Volatile.Read(ref _pathCount);

    private int _pathCount;

    /// <summary>Contexts that "do not respond": no candidates, reported as skipped.</summary>
    public Func<INode, bool>? Unresponsive { get; set; }

    public IEnumerable<SelectorDiagnostic> Check(Segment segment) => Vocabulary.Check(segment, Tech);

    public ValueTask<INode> GetRootAsync(CancellationToken cancellationToken) => ValueTask.FromResult<INode>(Root);

    public async ValueTask<FindResult> FindAsync(INode context, Segment segment, Combinator combinator, CancellationToken cancellationToken)
    {
        FindCalls.Enqueue((context, segment, combinator));
        if (BeforeFind is not null)
        {
            await BeforeFind(context, cancellationToken);
        }

        if (Unresponsive?.Invoke(context) == true)
        {
            return new FindResult([], [$"{context.Role} '{context.GetAttribute("name")}'"]);
        }

        var node = (FakeNode)context;
        if (combinator == Combinator.Child)
        {
            return FindResult.Of([.. node.Children]);
        }

        var descendants = node.Descendants().ToList();
        if (!ReportNesting)
        {
            return FindResult.Of(descendants);
        }

        var index = descendants.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i);
        var containers = descendants.Select(n => n.Parent is { } p && p != node && index.TryGetValue(p, out var pi) ? pi : -1).ToArray();
        return new FindResult(descendants, [], containers);
    }
}

/// <summary>A desktop resembling the TestApps (WPF, WinForms) plus a Notepad window.</summary>
public static class FakeTree
{
    public static FakeNode Desktop()
    {
        var wpf = new FakeNode("window", ("aid", "MainWindow"), ("name", "Uix TestApp (WPF)"), ("process", "Uix.TestApp.Wpf.exe"), ("fw", "WPF"), ("class", "Window"));
        wpf.Add(
            new FakeNode("text", ("aid", "IntroText"), ("name", "Target app for Uix tests."), ("fw", "WPF")),
            new FakeNode("button", ("aid", "ClickTargetButton"), ("name", "Click me"), ("fw", "WPF"), ("class", "Button"))
                .Add(new FakeNode("text", ("name", "Click me"), ("fw", "WPF"))),
            new FakeNode("text", ("aid", "ClickCounterText"), ("name", "Clicks: 0"), ("fw", "WPF")),
            new FakeNode("button", ("aid", "FreezeButton"), ("name", "UI 10 s einfrieren"), ("fw", "WPF"), ("class", "Button")),
            new FakeNode("group", ("aid", "FormGroup"), ("name", "Form"), ("fw", "WPF")).Add(
                new FakeNode("text", ("name", "Name:"), ("fw", "WPF")),
                new FakeNode("edit", ("aid", "NameTextBox"), ("fw", "WPF")),
                new FakeNode("checkbox", ("aid", "NewsletterCheckBox"), ("name", "Subscribe to newsletter"), ("fw", "WPF"))),
            new FakeNode("list", ("aid", "ItemsList"), ("fw", "WPF")).Add(
                Item("Rechnung 1001"), Item("Rechnung 1002"), Item("Rechnung 1003"), Item("Gutschrift 2001"), Item("Ümlaut-Eintrag äöü ß")),
            new FakeNode("list", ("aid", "BigList"), ("name", "500 Zeilen"), ("fw", "WPF")).Add(
                Enumerable.Range(1, 5).Select(i => Item($"Zeile {i:000}")).ToArray()));

        var winForms = new FakeNode("window", ("aid", "MainForm"), ("name", "Uix TestApp (WinForms)"), ("process", "Uix.TestApp.WinForms.exe"), ("fw", "WinForm"), ("class", "WindowsForms10.Window.8.app.0.1"));
        winForms.Add(
            new FakeNode("button", ("aid", "OkButton"), ("name", "OK"), ("fw", "WinForm")),
            new FakeNode("list", ("aid", "ItemsListBox"), ("fw", "WinForm")).Add(Item("Rechnung 1001"), Item("Rechnung 1002")),
            new FakeNode("tree", ("aid", "CategoryTree"), ("fw", "WinForm")).Add(
                new FakeNode("treeitem", ("name", "Dokumente")).Add(
                    new FakeNode("treeitem", ("name", "Rechnungen")),
                    new FakeNode("treeitem", ("name", "Gutschriften"))),
                new FakeNode("treeitem", ("name", "Archiv"))));

        // Nested panes: "pane >> button" reaches the same button through two contexts (de-duplication).
        var notepad = new FakeNode("window", ("name", "Unbenannt - Editor"), ("process", "notepad.exe"), ("class", "Notepad"), ("fw", "Win32"));
        notepad.Add(
            new FakeNode("document", ("aid", "15"), ("class", "Edit")),
            new FakeNode("pane", ("aid", "OuterPane")).Add(
                new FakeNode("pane", ("aid", "InnerPane")).Add(
                    new FakeNode("button", ("name", "Click me"), ("aid", "NotepadButton")))));

        return new FakeNode("pane", ("name", "Desktop 1"), ("class", "#32769")).Add(wpf, winForms, notepad);
    }

    /// <summary>
    /// <see cref="Desktop"/> plus generator edge cases in the WPF window (mirrors the TestApp's "Generator" group):
    /// a GUID and a numeric aid, the same button name in two groups, three identical buttons without any stable key.
    /// </summary>
    public static FakeNode WithGeneratorCases(string volatileAid = "3f2504e0-4f89-11d3-9a0c-0305e82c3301")
    {
        var desktop = Desktop();
        var wpf = desktop.Children[0];
        wpf.Add(new FakeNode("group", ("aid", "GeneratorGroup"), ("name", "Generator"), ("fw", "WPF")).Add(
            new FakeNode("button", ("aid", volatileAid), ("name", "Speichern"), ("class", "Button"), ("fw", "WPF")),
            new FakeNode("button", ("aid", "4711"), ("name", "Drucken"), ("class", "Button"), ("fw", "WPF")),
            new FakeNode("group", ("aid", "LeftGroup"), ("name", "Links")).Add(new FakeNode("button", ("name", "Übernehmen"), ("class", "Button"))),
            new FakeNode("group", ("aid", "RightGroup"), ("name", "Rechts")).Add(new FakeNode("button", ("name", "Übernehmen"), ("class", "Button"))),
            new FakeNode("pane").Add(
                new FakeNode("button", ("name", "Löschen"), ("class", "Button")),
                new FakeNode("button", ("name", "Löschen"), ("class", "Button")),
                new FakeNode("button", ("name", "Löschen"), ("class", "Button")))));
        return desktop;
    }

    /// <summary>A UWP app: frame window (ApplicationFrameHost.exe) → content window (CalculatorApp.exe) → buttons.</summary>
    public static FakeNode WithUwpCalculator(int instances = 1)
    {
        var desktop = Desktop();
        for (var i = 0; i < instances; i++)
        {
            desktop.Add(new FakeNode("window", ("name", "Rechner"), ("class", "ApplicationFrameWindow"), ("process", "ApplicationFrameHost.exe"), ("fw", "Win32")).Add(
                new FakeNode("pane", ("aid", "TitleBar"), ("process", "ApplicationFrameHost.exe")).Add(
                    new FakeNode("button", ("aid", "Close"), ("name", "Schließen"), ("process", "ApplicationFrameHost.exe"))),
                new FakeNode("window", ("name", "Rechner"), ("class", "Windows.UI.Core.CoreWindow"), ("process", "CalculatorApp.exe"), ("fw", "XAML")).Add(
                    new FakeNode("group", ("aid", "NumberPad"), ("name", "Ziffernblock"), ("process", "CalculatorApp.exe")).Add(
                        new FakeNode("button", ("aid", "num7Button"), ("name", "Sieben"), ("class", "Button"), ("process", "CalculatorApp.exe")),
                        new FakeNode("button", ("aid", "num8Button"), ("name", "Acht"), ("class", "Button"), ("process", "CalculatorApp.exe"))))));
        }

        return desktop;
    }

    /// <summary>
    /// S12a: a window with a form (mirrors the WPF TestApp's "Formular" group): unnamed edits next to static labels, one edit
    /// with <c>labeledby</c>, a comment box below its label and a check box near a hint. Rectangles in physical pixels.
    /// </summary>
    public static FakeNode WithForm()
    {
        var desktop = Desktop();
        var window = new FakeNode("window", ("aid", "FormWindow"), ("name", "Formular"), ("process", "form.exe"), ("class", "Window")).At(0, 0, 800, 600);
        window.Add(
            new FakeNode("group", ("aid", "PersonGroup"), ("name", "Person")).At(10, 10, 500, 200).Add(
                new FakeNode("text", ("name", "Vorname:")).At(20, 20, 80, 20),
                new FakeNode("edit", ("class", "TextBox")).At(110, 20, 200, 20),
                new FakeNode("text", ("name", "Nachname:")).At(20, 50, 80, 20),
                new FakeNode("edit", ("class", "TextBox")).At(110, 50, 200, 20),
                new FakeNode("text", ("name", "IBAN:")).At(20, 80, 80, 20),
                new FakeNode("edit", ("class", "TextBox")).At(110, 80, 300, 20),
                new FakeNode("button", ("name", "Prüfen"), ("class", "Button")).At(420, 80, 60, 20),
                new FakeNode("text", ("name", "Benutzername:")).At(20, 110, 80, 20),
                new FakeNode("edit", ("labeledby", "Benutzername:"), ("class", "TextBox")).At(110, 110, 200, 20)),
            new FakeNode("group", ("aid", "CommentGroup"), ("name", "Kommentar")).At(10, 250, 500, 200).Add(
                new FakeNode("text", ("name", "Kommentar:")).At(20, 260, 100, 20),
                new FakeNode("edit", ("class", "TextBox")).At(20, 285, 400, 100),
                new FakeNode("text", ("aid", "ProxyHint"), ("name", "Hinweis")).At(430, 285, 60, 20),
                new FakeNode("checkbox", ("class", "CheckBox")).At(430, 310, 20, 20)));
        desktop.Add(window);
        return desktop;
    }

    private static FakeNode Item(string name) => new FakeNode("listitem", ("name", name)).Add(new FakeNode("text", ("name", name)));
}
