using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Uix.Core.Drivers;

namespace Uix.Tests.Shared;

/// <summary>
/// The WinForms TestApp in <c>--ocr</c> mode (S25): a GDI canvas (<c>OcrCanvas</c>, no UIA children) with known words. stdin commands
/// <c>rects</c> (ink rectangle per word, physical screen pixels) and <c>cover on|off</c> (an owned window over <c>Geheimtext</c>).
/// Disposing closes stdin (the app exits) and waits for the process.
/// </summary>
internal sealed class OcrTestApp : IDisposable
{
    public const string Title = "Uix OCR Canvas";

    /// <summary>Selector of the canvas pane.</summary>
    public const string Canvas = "window[name=\"Uix OCR Canvas\"] >> pane[aid=\"OcrCanvas\"]";

    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private bool _disposed;

    private OcrTestApp(Process process)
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

    /// <param name="scale">Drawing scale (1.5 = like a 150 % display).</param>
    public static async Task<OcrTestApp> LaunchAsync(float scale = 1f, string position = "160,160", string? clickLog = null)
    {
        var exe = RepoPaths.TestAppWinFormsExe;
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("TestApp not built", exe);
        }

        var arguments = string.Create(CultureInfo.InvariantCulture, $"--ocr --topmost --position {position} --ocr-scale {scale}");
        if (clickLog is not null)
        {
            arguments += $" --click-log \"{clickLog}\"";
        }

        var start = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        var app = new OcrTestApp(Process.Start(start) ?? throw new InvalidOperationException("TestApp did not start."));
        try
        {
            await app.WaitForLineAsync("ready", TimeSpan.FromSeconds(20));
            await Task.Delay(300); // first paint
            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>Ink rectangles of the drawn words (a word that occurs twice has two).</summary>
    public async Task<IReadOnlyList<(string Text, NodeBounds Ink)>> RectsAsync()
    {
        var output = await CommandAsync("rects");
        return output.Where(l => l.StartsWith("word ", StringComparison.Ordinal)).Select(l =>
        {
            var parts = l.Split(' ');
            var r = parts[2].Split(',').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            return (parts[1], new NodeBounds(r[0], r[1], r[2], r[3]));
        }).ToArray();
    }

    /// <summary>Sends a command; returns the lines printed before its <c>ok</c>.</summary>
    public async Task<IReadOnlyList<string>> CommandAsync(string command, TimeSpan? timeout = null)
    {
        await _process.StandardInput.WriteLineAsync(command);
        await _process.StandardInput.FlushAsync();
        var lines = new List<string>();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        while (await _lines.Reader.ReadAsync(cts.Token) is var line && line != "ok " + command)
        {
            lines.Add(line);
        }

        return lines;
    }

    private async Task WaitForLineAsync(string expected, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (await _lines.Reader.ReadAsync(cts.Token) != expected)
        {
        }
    }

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
    }
}
