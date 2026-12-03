using System.Text;

namespace Uix.TestApp.WinForms;

/// <summary>
/// Target window of the action tests (S20, <c>--actions</c>). WinForms is where UIA <c>Invoke</c> blocks behind a modal dialog
/// (probe P2): <c>DialogButton</c> opens one (closing itself after <c>--dialog-autoclose-ms</c>, if given), <c>OkButton</c> has its own
/// window (MSAA default action, D2), the tool strip button has none (hardware in <c>auto</c>). Every reaction is a line in the
/// action log (list and, with <c>--action-log PATH</c>, a file); typed text never appears, only lengths.
/// </summary>
internal sealed class ActionsForm : Form
{
    private const int WsExTopmost = 0x00000008;

    private readonly bool _startTopmost;
    private readonly string? _logPath;
    private readonly ListBox _log;

    public ActionsForm(bool startTopmost, string? logPath, int dialogAutoCloseMs)
    {
        _startTopmost = startTopmost;
        _logPath = logPath;
        Name = "ActionsForm";
        Text = "Uix TestApp Actions (WinForms)";
        ClientSize = new Size(460, 420);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var tools = new ToolStrip { Name = "ActionToolStrip" };
        var toolButton = new ToolStripButton("Werkzeug") { Name = "ToolButton" };
        toolButton.Click += (_, _) => Log("click ToolButton");
        tools.Items.Add(toolButton);

        var ok = new Button { Name = "OkButton", Text = "OK", Location = new Point(12, 40), Size = new Size(100, 28) };
        ok.Click += (_, _) => Log("click OkButton");

        var dialog = new Button { Name = "DialogButton", Text = "Dialog…", Location = new Point(124, 40), Size = new Size(100, 28) };
        dialog.Click += (_, _) =>
        {
            Log("dialog open");
            using var confirm = new ConfirmForm(dialogAutoCloseMs);
            confirm.ShowDialog(this);
            Log("dialog closed");
        };

        var toggle = new CheckBox { Name = "ToggleCheck", Text = "Option", Location = new Point(240, 44), AutoSize = true };
        toggle.CheckedChanged += (_, _) => Log($"toggle ToggleCheck={toggle.Checked}");

        var name = new TextBox { Name = "NameTextBox", Location = new Point(12, 84), Width = 220 };
        var password = new TextBox { Name = "PasswordTextBox", Location = new Point(240, 84), Width = 200, UseSystemPasswordChar = true };
        password.TextChanged += (_, _) => Log($"password length {password.TextLength}");

        var mode = new ComboBox { Name = "ModeComboBox", Location = new Point(12, 118), Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange(["Einfach", "Erweitert", "Experte"]);
        mode.SelectedIndex = 0;
        mode.SelectedIndexChanged += (_, _) => Log($"select ModeComboBox={mode.SelectedItem}");

        var items = new ListBox { Name = "ItemsListBox", Location = new Point(240, 118), Size = new Size(200, 96) };
        items.Items.AddRange(["Alpha", "Beta", "Gamma", "Delta"]);
        items.SelectedIndexChanged += (_, _) => Log($"select ItemsListBox={items.SelectedItem}");

        _log = new ListBox { Name = "ActionLogBox", Location = new Point(12, 224), Size = new Size(428, 180) };
        Controls.AddRange([tools, ok, dialog, toggle, name, password, mode, items, _log]);
        Log("ready");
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

    private void Log(string line)
    {
        _log.Items.Add(line);
        _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
        if (_logPath is not null)
        {
            File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
        }
    }

    /// <summary>The modal dialog: "Uix Dialog" with an OK button; closes itself after the given time (0 = never).</summary>
    private sealed class ConfirmForm : Form
    {
        public ConfirmForm(int autoCloseMs)
        {
            Name = "ConfirmForm";
            Text = "Uix Dialog";
            ClientSize = new Size(240, 100);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            var ok = new Button { Name = "DialogOkButton", Text = "OK", Location = new Point(80, 36), Size = new Size(80, 28), DialogResult = DialogResult.OK };
            Controls.Add(ok);
            AcceptButton = ok;
            if (autoCloseMs > 0)
            {
                var timer = new System.Windows.Forms.Timer { Interval = autoCloseMs };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Close();
                };
                timer.Start();
            }
        }
    }
}
