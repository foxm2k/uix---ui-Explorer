using System.Globalization;
using System.Windows;

namespace Uix.TestApp.Wpf;

/// <summary>
/// Arguments: <c>--topmost</c>, <c>--position x,y</c> (DIP),
/// <c>--hang-event &lt;name&gt; [--hang-ms n]</c>: every time the named event is signalled, the UI thread blocks for
/// n ms (default 4000). Lets tests make the app "hang" without sending it any input.
/// <c>--actions [--action-log PATH] [--delay-ms N] [--input-log PATH]</c>: the action test window instead of the main window (S20);
/// <c>--input-log</c> writes the input diagnosis of <see cref="InputDiagnostics"/>.
/// <c>--title T</c>: the window title (two live apps side by side).
/// <c>--live</c>: a list that changes on stdin commands instead of the main window (S24, <see cref="LiveWindow"/>).
/// <c>--software-rendering</c>: WPF renders on the CPU (pixel tests, S10). Hardware-rendered content was not on screen in
/// background/automation sessions (even <c>PrintWindow</c> gave a white client area), GDI-presented content is.
/// </summary>
public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        string? hangEvent = null;
        var hangMs = 4000;
        var actions = e.Args.Contains("--actions");
        string? actionLog = null;
        var delayMs = 1000;
        string? inputLog = null;
        for (var i = 0; i + 1 < e.Args.Length; i++)
        {
            switch (e.Args[i])
            {
                case "--action-log":
                    actionLog = e.Args[i + 1];
                    break;
                case "--delay-ms":
                    delayMs = int.Parse(e.Args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--input-log":
                    inputLog = e.Args[i + 1];
                    break;
            }
        }

        Window window = actions ? new ActionsWindow(actionLog, TimeSpan.FromMilliseconds(delayMs), inputLog)
            : e.Args.Contains("--live") ? new LiveWindow()
            : new MainWindow();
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
                case "--software-rendering":
                    System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                    break;
                case "--title" when i + 1 < e.Args.Length:
                    window.Title = e.Args[++i];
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
