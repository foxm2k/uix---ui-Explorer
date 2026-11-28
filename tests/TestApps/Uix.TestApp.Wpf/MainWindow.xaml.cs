using System.Windows;

namespace Uix.TestApp.Wpf;

public partial class MainWindow : Window
{
    private int _clicks;

    public MainWindow() => InitializeComponent();

    private void OnClickTarget(object sender, RoutedEventArgs e) => ClickCounter.Text = $"Clicks: {++_clicks}";
}
