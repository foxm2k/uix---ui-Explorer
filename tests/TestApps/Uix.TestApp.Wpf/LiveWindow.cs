using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Uix.TestApp.Wpf;

/// <summary>
/// <c>--live</c> (S24, <c>tree.watch</c>): a list whose entries change on commands from stdin, one per line; every command is
/// answered with <c>ok &lt;command&gt;</c> once the UI thread has applied it (stdin EOF closes the app):
/// <c>add NAME</c>, <c>remove NAME</c>, <c>rename OLD|NEW</c>, <c>label TEXT</c> (a text outside the list), <c>blink NAME</c>
/// (renamed and back: events without a change), <c>storm MS</c> (entries added and removed every 5 ms; <c>done storm</c> at the end),
/// <c>exit</c>.
/// </summary>
public sealed class LiveWindow : Window
{
    private readonly ListBox _list = new() { Height = 220 };
    private readonly TextBlock _label = new() { Text = "Status: bereit", Margin = new Thickness(0, 8, 0, 0) };

    public LiveWindow()
    {
        Title = "Uix Live TestApp";
        Width = 360;
        Height = 340;
        AutomationProperties.SetAutomationId(this, "LiveWindow");
        AutomationProperties.SetAutomationId(_list, "LiveList");
        AutomationProperties.SetAutomationId(_label, "LiveLabel");
        foreach (var name in new[] { "Eintrag 1", "Eintrag 2", "Eintrag 3" })
        {
            _list.Items.Add(Item(name));
        }

        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(_list);
        panel.Children.Add(_label);
        Content = panel;
        new Thread(ReadCommands) { IsBackground = true, Name = "LiveCommands" }.Start();
    }

    private static ListBoxItem Item(string name) => new() { Content = name };

    private void ReadCommands()
    {
        while (Console.In.ReadLine() is { } line)
        {
            var command = line.Trim();
            if (command.Length == 0)
            {
                continue;
            }

            Dispatcher.Invoke(() => Apply(command));
            Console.Out.WriteLine("ok " + command);
            Console.Out.Flush();
            if (command == "exit")
            {
                return;
            }
        }

        Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
    }

    private void Apply(string command)
    {
        var space = command.IndexOf(' ');
        var verb = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..];
        switch (verb)
        {
            case "add":
                _list.Items.Add(Item(argument));
                break;
            case "remove":
                _list.Items.Remove(Find(argument));
                break;
            case "rename":
                var parts = argument.Split('|');
                Find(parts[0]).Content = parts[1];
                break;
            case "label":
                _label.Text = argument;
                break;
            case "blink":
                var item = Find(argument);
                item.Content = argument + "*";
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    item.Content = argument;
                };
                timer.Start();
                break;
            case "storm":
                Storm(TimeSpan.FromMilliseconds(int.Parse(argument, System.Globalization.CultureInfo.InvariantCulture)));
                break;
            case "exit":
                Application.Current.Shutdown();
                break;
        }
    }

    private ListBoxItem Find(string name) =>
        _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Content == name) ?? throw new InvalidOperationException($"no entry '{name}'");

    /// <summary>Thousands of changes: every 5 ms ten entries come and the previous ten go (P-E1: ~370 UIA events/s).</summary>
    private void Storm(TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        var added = new List<ListBoxItem>();
        var n = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) =>
        {
            foreach (var old in added)
            {
                _list.Items.Remove(old);
            }

            added.Clear();
            if (DateTime.UtcNow >= end)
            {
                timer.Stop();
                Console.Out.WriteLine("done storm");
                Console.Out.Flush();
                return;
            }

            for (var i = 0; i < 10; i++)
            {
                var item = Item($"Sturm {++n}");
                added.Add(item);
                _list.Items.Add(item);
            }
        };
        timer.Start();
    }
}
