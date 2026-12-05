using System.Globalization;

namespace Uix.TestApp.WinForms;

/// <summary>
/// Arguments: <c>--topmost</c>, <c>--position x,y</c> (physical pixels); <c>--actions [--action-log PATH]
/// [--dialog-autoclose-ms N]</c>: the action test window instead of the main window (S20); <c>--live</c>: a list that changes on stdin
/// commands (S24, <see cref="LiveForm"/>); <c>--ocr [--ocr-scale F] [--click-log PATH] [--title T]</c>: the GDI canvas for OCR (S25,
/// <see cref="OcrForm"/>).
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var topmost = args.Contains("--topmost");
        string? actionLog = null;
        var autoClose = 0;
        Point? position = null;
        var ocrScale = 1f;
        string? clickLog = null;
        string? title = null;
        for (var i = 0; i + 1 < args.Length; i++)
        {
            switch (args[i])
            {
                case "--position":
                    var xy = args[i + 1].Split(',');
                    position = new Point(int.Parse(xy[0], CultureInfo.InvariantCulture), int.Parse(xy[1], CultureInfo.InvariantCulture));
                    break;
                case "--action-log":
                    actionLog = args[i + 1];
                    break;
                case "--ocr-scale":
                    ocrScale = float.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--click-log":
                    clickLog = args[i + 1];
                    break;
                case "--title":
                    title = args[i + 1];
                    break;
                case "--dialog-autoclose-ms":
                    autoClose = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
            }
        }

        Form form = args.Contains("--actions") ? new ActionsForm(topmost, actionLog, autoClose)
            : args.Contains("--live") ? new LiveForm(topmost)
            : args.Contains("--ocr") ? new OcrForm(topmost, ocrScale, clickLog, title)
            : new MainForm(topmost);
        if (position is { } p)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = p;
        }

        Application.Run(form);
    }
}
