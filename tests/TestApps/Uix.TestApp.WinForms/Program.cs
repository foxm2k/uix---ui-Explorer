using System.Globalization;

namespace Uix.TestApp.WinForms;

/// <summary>Arguments: <c>--topmost</c>, <c>--position x,y</c> (physical pixels).</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var form = new MainForm(startTopmost: args.Contains("--topmost"));
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--position" when i + 1 < args.Length:
                    var xy = args[++i].Split(',');
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(int.Parse(xy[0], CultureInfo.InvariantCulture), int.Parse(xy[1], CultureInfo.InvariantCulture));
                    break;
            }
        }

        Application.Run(form);
    }
}
