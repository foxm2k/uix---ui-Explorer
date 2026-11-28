using System.Globalization;
using System.Windows;

namespace Uix.TestApp.Wpf;

/// <summary>
/// Arguments: <c>--topmost</c>, <c>--position x,y</c> (DIP),
/// <c>--hang-event &lt;name&gt; [--hang-ms n]</c>: every time the named event is signalled, the UI thread blocks for
/// n ms (default 4000). Lets tests make the app "hang" without sending it any input.
/// </summary>
public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        var window = new MainWindow();
        string? hangEvent = null;
        var hangMs = 4000;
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
                    window.Left = double.Parse(xy[0], CultureInfo.InvariantCulture);
                    window.Top = double.Parse(xy[1], CultureInfo.InvariantCulture);
                    break;
                case "--hang-event" when i + 1 < e.Args.Length:
                    hangEvent = e.Args[++i];
                    break;
                case "--hang-ms" when i + 1 < e.Args.Length:
                    hangMs = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
                    break;
            }
        }

        window.Show();
        if (hangEvent is not null)
        {
            StartHangListener(hangEvent, TimeSpan.FromMilliseconds(hangMs));
        }
    }

    private void StartHangListener(string eventName, TimeSpan duration)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        var thread = new Thread(() =>
        {
            while (signal.WaitOne())
            {
                Dispatcher.BeginInvoke(() => Wpf.MainWindow.Freeze(duration));
            }
        })
        {
            IsBackground = true,
            Name = "HangListener",
        };
        thread.Start();
    }
}
