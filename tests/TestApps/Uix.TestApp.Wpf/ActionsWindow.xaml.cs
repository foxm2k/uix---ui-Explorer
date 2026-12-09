using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Uix.TestApp.Wpf;

/// <summary>
/// Target window of the action tests (S20, <c>--actions</c>). Every reaction is a line in the action log: the list at the bottom
/// and, with <c>--action-log PATH</c>, a UTF-8 file (one line per event, flushed at once). Lines never contain typed text, only
/// lengths (the log stands in for "what the app received").
/// </summary>
public partial class ActionsWindow : Window
{
    private readonly string? _logPath;
    private readonly TimeSpan _delay;
    private int _clicks;

    public ActionsWindow(string? logPath, TimeSpan delay, string? inputLogPath = null)
    {
        _logPath = logPath;
        _delay = delay;
        InitializeComponent();
        if (inputLogPath is not null)
        {
            _ = new InputDiagnostics(this, MouseTarget, inputLogPath);
        }

        VirtualList.ItemsSource = Enumerable.Range(1, 1000).Select(i => $"Eintrag {i:0000}").ToArray();
        Log("ready");
    }

    private void Log(string line)
    {
        ActionLog.Items.Add(line);
        ActionLog.ScrollIntoView(line);
        if (_logPath is not null)
        {
            File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
        }
    }

    private void OnInvokeButton(object sender, RoutedEventArgs e)
    {
        ClickCounter.Text = $"Clicks: {++_clicks}";
        Log("click InvokeButton");
    }

    private void OnDuplicate(object sender, RoutedEventArgs e) => OnTarget(sender, e);

    private void OnTarget(object sender, RoutedEventArgs e) =>
        Log($"click {System.Windows.Automation.AutomationProperties.GetAutomationId((DependencyObject)sender)}");

    private void OnDialogButton(object sender, RoutedEventArgs e)
    {
        Log("dialog open");
        var dialog = new Window
        {
            Title = "Uix Dialog (WPF)",
            Owner = this,
            Width = 240,
            Height = 120,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Button { Content = "OK", Name = "DialogOk", Margin = new Thickness(40, 20, 40, 20), IsDefault = true },
        };
        ((Button)dialog.Content).Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
        Log("dialog closed");
    }

    private void OnMouseTarget(object sender, MouseButtonEventArgs e)
    {
        var modifiers = Keyboard.Modifiers == ModifierKeys.None ? "" : " " + Keyboard.Modifiers.ToString().Replace(", ", "+", StringComparison.Ordinal);
        var position = e.GetPosition(MouseTarget);
        Log(string.Create(CultureInfo.InvariantCulture, $"mouse {e.ChangedButton} x{e.ClickCount}{modifiers} at {position.X:0},{position.Y:0}"));
    }

    private void OnToggle(object sender, RoutedEventArgs e) => Log($"toggle ToggleCheck={ToggleCheck.IsChecked}");

    private void OnExpander(object sender, RoutedEventArgs e) => Log($"expand DetailsExpander={DetailsExpander.IsExpanded}");

    private void OnKeyTarget(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
        {
            return;
        }

        var parts = new List<string>();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            parts.Add("Ctrl");
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            parts.Add("Shift");
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            parts.Add("Alt");
        }

        parts.Add(key.ToString());
        Log("key " + string.Join('+', parts));
    }

    private void OnPassword(object sender, RoutedEventArgs e) => Log($"password length {PasswordInput.Password.Length}");

    private void OnModeCombo(object sender, SelectionChangedEventArgs e) =>
        Log($"select ModeCombo={(ModeCombo.SelectedItem as ComboBoxItem)?.Content}");

    private void OnChoiceList(object sender, SelectionChangedEventArgs e) =>
        Log($"select ChoiceList={string.Join(',', ChoiceList.SelectedItems.Cast<ListBoxItem>().Select(i => i.Content).OrderBy(c => c?.ToString(), StringComparer.Ordinal))}");

    private void OnVirtualList(object sender, SelectionChangedEventArgs e) => Log($"select VirtualList={VirtualList.SelectedItem}");

    private void OnArmEnable(object sender, RoutedEventArgs e)
    {
        DelayedEnableButton.IsEnabled = false;
        After(() => DelayedEnableButton.IsEnabled = true);
        Log("armed enable");
    }

    private void OnArmShow(object sender, RoutedEventArgs e)
    {
        AppearingButton.Visibility = Visibility.Collapsed;
        After(() => AppearingButton.Visibility = Visibility.Visible);
        Log("armed show");
    }

    private void OnArmMove(object sender, RoutedEventArgs e)
    {
        // Moves 6 px every 30 ms for the delay, then stays.
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var left = Canvas.GetLeft(MovingButton);
            Canvas.SetLeft(MovingButton, left >= 200 ? 0 : left + 6);
            if (DateTime.UtcNow - start >= _delay)
            {
                timer.Stop();
            }
        };
        timer.Start();
        Log("armed move");
    }

    private void OnArmCover(object sender, RoutedEventArgs e)
    {
        CoverLabel.Visibility = Visibility.Visible;
        After(() => CoverLabel.Visibility = Visibility.Collapsed);
        Log("armed cover");
    }

    private void After(Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = _delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }
}
