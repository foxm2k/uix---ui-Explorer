using System.Windows;

namespace Uix.TestApp.Wpf;

public partial class MainWindow : Window
{
    /// <summary>Number of rows in <c>BigList</c> (performance target: tree.children ≤ 200 ms for ≤ 500 children).</summary>
    public const int BigListCount = 500;

    private int _clicks;

    public MainWindow()
    {
        InitializeComponent();
        BigList.ItemsSource = Enumerable.Range(1, BigListCount).Select(i => $"Zeile {i:000}").ToArray();

        // A generated id like many frameworks produce: different on every start, so a selector must not use it.
        System.Windows.Automation.AutomationProperties.SetAutomationId(VolatileButton, Guid.NewGuid().ToString());
    }

    /// <summary>Blocks the UI thread, so UIA calls into this app hang (watchdog / Timeout tests).</summary>
    public static void Freeze(TimeSpan duration) => Thread.Sleep(duration);

    private void OnClickTarget(object sender, RoutedEventArgs e) => ClickCounter.Text = $"Clicks: {++_clicks}";

    private void OnFreeze(object sender, RoutedEventArgs e) => Freeze(TimeSpan.FromSeconds(10));
}
