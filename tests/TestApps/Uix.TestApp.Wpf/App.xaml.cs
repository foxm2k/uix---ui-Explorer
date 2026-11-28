using System.Windows;

namespace Uix.TestApp.Wpf;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        var window = new MainWindow();
        for (var i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i])
            {
                case "--topmost":
                    window.Topmost = true;
                    break;
                case "--position" when i + 1 < e.Args.Length:
                    var xy = e.Args[++i].Split(',');
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
                    window.Top = double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
                    break;
            }
        }

        window.Show();
    }
}
