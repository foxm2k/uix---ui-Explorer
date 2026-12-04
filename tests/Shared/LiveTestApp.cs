using System.Diagnostics;
using System.Threading.Channels;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace Uix.Tests.Shared;

/// <summary>
/// A TestApp in <c>--live</c> mode (S24): a list that changes on stdin commands, each acknowledged with <c>ok &lt;command&gt;</c>
/// (WPF: <c>LiveWindow</c>, WinForms: <c>LiveForm</c>). Disposing closes stdin (the app exits) and waits for the process.
/// </summary>
internal sealed class LiveTestApp : IDisposable
{
    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private readonly UIA3Automation _automation = new();
    private bool _disposed;

    private LiveTestApp(Process process)
    {
        _process = process;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    _lines.Writer.TryWrite(line);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // process gone
            }

            _lines.Writer.TryComplete();
        });
    }

    public int ProcessId => _process.Id;

    /// <summary>The app's window in the test's own UIA instance.</summary>
    public Window Window { get; private set; } = null!;

    /// <param name="extraArguments">Appended to the command line, e.g. <c>--hang-event NAME --hang-ms 6000</c> (WPF).</param>
    public static LiveTestApp Launch(TestAppKind kind = TestAppKind.Wpf, string? extraArguments = null)
    {
        var (exe, arguments) = kind switch
        {
            TestAppKind.WinForms => (RepoPaths.TestAppWinFormsExe, "--live --topmost --position 700,140"),
            _ => (RepoPaths.TestAppWpfExe, "--live --topmost --position 140,140"),
        };
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("TestApp not built", exe);
        }

        var start = new ProcessStartInfo(exe, $"{arguments} {extraArguments}".TrimEnd())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        var app = new LiveTestApp(Process.Start(start) ?? throw new InvalidOperationException("TestApp did not start."));
        try
        {
            // Not FlaUI's Application: disposing it closes the app.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            var desktop = app._automation.GetDesktop();
            while ((app.Window = desktop.FindFirstChild(cf => cf.ByProcessId(app.ProcessId))?.AsWindow()!) is null)
            {
                if (app._process.HasExited || DateTime.UtcNow > deadline)
                {
                    throw new InvalidOperationException("TestApp window did not appear.");
                }

                Thread.Sleep(50);
            }

            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>Sends a command and waits until the app has applied it.</summary>
    public async Task CommandAsync(string command, TimeSpan? timeout = null)
    {
        await _process.StandardInput.WriteLineAsync(command);
        await _process.StandardInput.FlushAsync();
        await WaitForLineAsync("ok " + command, timeout);
    }

    /// <summary>Waits for an output line of the app (e.g. <c>done storm</c>).</summary>
    public async Task WaitForLineAsync(string expected, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        while (await _lines.Reader.ReadAsync(cts.Token) is var line)
        {
            if (line == expected)
            {
                return;
            }
        }
    }

    /// <summary>An element of the app found by name in the test's own UIA instance.</summary>
    public AutomationElement? FindByName(string name) => Window.FindFirstDescendant(cf => cf.ByName(name));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _process.StandardInput.Close(); // EOF: the app exits
            if (!_process.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                _process.Kill();
                _process.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // already gone
        }

        _process.Dispose();
        _automation.Dispose();
    }
}
