using System.Windows;

namespace Uix.Inspector;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        InspectorOptions options;
        try
        {
            options = InspectorOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Uix Inspector", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }

        var log = new FileInspectorLog();
        log.Info($"Uix Inspector starting (pipe {options.PipeName}{(options.DevWebSocket ? ", dev bridge" : "")})");
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            log.Error($"unhandled: {e.Exception}");
            e.Handled = true;
        };
        var exitCode = app.Run(new MainWindow(options, log));
        log.Info("Uix Inspector stopped");
        return exitCode;
    }
}
