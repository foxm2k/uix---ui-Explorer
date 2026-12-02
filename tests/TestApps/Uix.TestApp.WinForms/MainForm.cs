namespace Uix.TestApp.WinForms;

/// <summary>
/// WinForms target for Uix tests. In WinForms the UIA AutomationId is the control's <see cref="Control.Name"/>,
/// so every control below has a fixed name.
/// </summary>
internal sealed class MainForm : Form
{
    private const int WsExTopmost = 0x00000008;

    /// <summary>
    /// Creates the window with WS_EX_TOPMOST (like WPF's Topmost). Setting <see cref="Form.TopMost"/> later from a
    /// background process (tests) marks the window topmost but does not lift it above the foreground window.
    /// </summary>
    private readonly bool _startTopmost;

    public MainForm(bool startTopmost)
    {
        _startTopmost = startTopmost;
        Name = "MainForm";
        Text = "Uix TestApp (WinForms)";
        ClientSize = new Size(440, 400);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var intro = new Label
        {
            Name = "IntroLabel",
            Text = "WinForms target app for Uix tests.",
            Location = new Point(12, 12),
            AutoSize = true,
        };

        var clicks = 0;
        var counter = new Label { Name = "ClickCounterLabel", Text = "Clicks: 0", Location = new Point(140, 44), AutoSize = true };
        var ok = new Button { Name = "OkButton", Text = "OK", Location = new Point(12, 38), Size = new Size(110, 30) };
        ok.Click += (_, _) => counter.Text = $"Clicks: {++clicks}";

        var nameLabel = new Label { Name = "NameLabel", Text = "&Name:", Location = new Point(12, 84), AutoSize = true };
        var nameBox = new TextBox { Name = "NameTextBox", Location = new Point(80, 80), Width = 200 };
        var newsletter = new CheckBox { Name = "NewsletterCheckBox", Text = "Newsletter abonnieren", Location = new Point(80, 110), AutoSize = true };

        var mode = new ComboBox { Name = "ModeComboBox", Location = new Point(80, 140), Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange(["Einfach", "Erweitert", "Experte"]);
        mode.SelectedIndex = 0;

        var items = new ListBox { Name = "ItemsListBox", Location = new Point(12, 180), Size = new Size(200, 200) };
        items.Items.AddRange(["Rechnung 1001", "Rechnung 1002", "Rechnung 1003", "Gutschrift 2001", "Ümlaut-Eintrag äöü ß"]);

        var tree = new TreeView { Name = "CategoryTree", Location = new Point(224, 180), Size = new Size(200, 200) };
        var documents = tree.Nodes.Add("Dokumente");
        documents.Nodes.Add("Rechnungen");
        documents.Nodes.Add("Gutschriften");
        tree.Nodes.Add("Archiv");
        documents.Expand();

        // S14: an empty panel with its own window handle, the attach point of the fake foreign driver in multi-tech tests
        // (stands in for a browser's render widget or a Java canvas).
        var foreignHost = new Panel { Name = "ForeignHostPanel", Location = new Point(300, 40), Size = new Size(128, 128), BorderStyle = BorderStyle.FixedSingle };

        Controls.AddRange([intro, ok, counter, nameLabel, nameBox, newsletter, mode, items, tree, foreignHost]);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_startTopmost)
            {
                cp.ExStyle |= WsExTopmost;
            }

            return cp;
        }
    }
}
