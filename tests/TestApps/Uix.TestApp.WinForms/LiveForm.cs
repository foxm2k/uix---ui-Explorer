namespace Uix.TestApp.WinForms;

/// <summary>
/// <c>--live</c> (S24): a Win32 list box (UIA via the MSAA proxy, no structure events, P-E1) whose entries change on stdin commands,
/// answered with <c>ok &lt;command&gt;</c>: <c>add NAME</c>, <c>remove NAME</c>, <c>rename OLD|NEW</c>, <c>exit</c>. stdin EOF closes it.
/// </summary>
internal sealed class LiveForm : Form
{
    private readonly ListBox _list = new() { Name = "LiveList", Dock = DockStyle.Fill };

    public LiveForm(bool topmost)
    {
        Text = "Uix Live WinForms";
        Name = "LiveForm";
        ClientSize = new Size(320, 240);
        TopMost = topmost;
        _list.Items.AddRange(["Eintrag 1", "Eintrag 2", "Eintrag 3"]);
        Controls.Add(_list);
        new Thread(ReadCommands) { IsBackground = true, Name = "LiveCommands" }.Start();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            // WS_EX_TOPMOST in CreateParams: TopMost alone does not lift a background process's window (CLAUDE.md).
            var cp = base.CreateParams;
            if (TopMost)
            {
                cp.ExStyle |= 0x8;
            }

            return cp;
        }
    }

    private void ReadCommands()
    {
        while (Console.In.ReadLine() is { } line)
        {
            var command = line.Trim();
            if (command.Length == 0)
            {
                continue;
            }

            Invoke(() => Apply(command));
            Console.Out.WriteLine("ok " + command);
            Console.Out.Flush();
            if (command == "exit")
            {
                return;
            }
        }

        BeginInvoke(Close);
    }

    private void Apply(string command)
    {
        var space = command.IndexOf(' ');
        var verb = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..];
        switch (verb)
        {
            case "add":
                _list.Items.Add(argument);
                break;
            case "remove":
                _list.Items.Remove(argument);
                break;
            case "rename":
                var parts = argument.Split('|');
                _list.Items[_list.Items.IndexOf(parts[0])] = parts[1];
                break;
            case "exit":
                Close();
                break;
        }
    }
}
