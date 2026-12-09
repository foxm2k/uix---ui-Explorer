using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Uix.Core.Drivers;

namespace Uix.Tests.Shared.Sap;

/// <summary>
/// The SAP-like test COM app (S30, <c>tests/TestApps/Uix.TestApp.Sap</c>): the fake SAP GUI served through <c>IDispatch</c> and
/// registered in the ROT under a test name of its own (no registry). Commands go over stdin (<see cref="CommandAsync"/>); disposing
/// closes stdin (the app exits) and waits for the process.
/// </summary>
internal sealed class SapTestApp : IDisposable
{
    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private bool _disposed;

    private SapTestApp(Process process, string rotName, string title)
    {
        _process = process;
        RotName = rotName;
        Title = title;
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

    /// <summary>The ROT name the app registered (<c>uix.sap.test.&lt;guid&gt;</c>).</summary>
    public string RotName { get; }

    /// <summary>The unique window title (anchor of every selector of a test).</summary>
    public string Title { get; }

    /// <summary>Selector of the main window (UIA; a borderless popup, so UIA calls it a <c>pane</c>).</summary>
    public string Window => $"pane[name=\"{Title}\", class=\"UixSapTestSession\"]";

    public static async Task<SapTestApp> LaunchAsync(string position = "140,140", double coordinateScale = 1, string? actionLog = null, int slowMs = 3000)
    {
        var exe = RepoPaths.TestAppSapExe;
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("SAP TestApp not built", exe);
        }

        var id = Guid.NewGuid().ToString("N")[..8];
        var rotName = $"uix.sap.test.{id}";
        var title = $"Uix SAP TestApp {id}";
        var arguments = string.Create(CultureInfo.InvariantCulture,
            $"--rot-name {rotName} --title \"{title}\" --position {position} --topmost --coords-scale {coordinateScale} --slow-ms {slowMs}");
        if (actionLog is not null)
        {
            arguments += $" --action-log \"{actionLog}\"";
        }

        var start = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        var app = new SapTestApp(Process.Start(start) ?? throw new InvalidOperationException("SAP TestApp did not start."), rotName, title);
        try
        {
            await app.WaitForLineAsync("ready", TimeSpan.FromSeconds(20));
            await Task.Delay(200); // first paint
            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>Sends a command; returns the lines printed before its <c>ok</c> (or the reply line for queries).</summary>
    public async Task<IReadOnlyList<string>> CommandAsync(string command, TimeSpan? timeout = null)
    {
        await _process.StandardInput.WriteLineAsync(command);
        await _process.StandardInput.FlushAsync();
        var lines = new List<string>();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        var query = command.Split(' ')[0] is "rect" or "calls" or "violations";
        while (true)
        {
            var line = await _lines.Reader.ReadAsync(cts.Token);
            if (line == "ok " + command)
            {
                return lines;
            }

            if (line.StartsWith("error ", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(line);
            }

            lines.Add(line);
            if (query && line.StartsWith("rect ", StringComparison.Ordinal))
            {
                return lines;
            }

            if (query && line.StartsWith("calls ", StringComparison.Ordinal))
            {
                return lines;
            }

            if (query && line.StartsWith("violations ", StringComparison.Ordinal))
            {
                var count = int.Parse(line["violations ".Length..], CultureInfo.InvariantCulture);
                for (var i = 0; i < count; i++)
                {
                    lines.Add(await _lines.Reader.ReadAsync(cts.Token));
                }

                return lines;
            }
        }
    }

    /// <summary>Physical rectangle of a component (relative id, e.g. <c>wnd[0]/usr/txtUIX-USER</c>).</summary>
    public async Task<NodeBounds> RectAsync(string id)
    {
        var line = (await CommandAsync("rect " + id))[^1];
        var r = line.Split(' ')[^1].Split(',').Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return new NodeBounds(r[0], r[1], r[2], r[3]);
    }

    public async Task<int> CallsAsync() => int.Parse((await CommandAsync("calls"))[^1]["calls ".Length..], CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<string>> ViolationsAsync() => [.. (await CommandAsync("violations")).Skip(1)];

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
            if (!_process.WaitForExit(TimeSpan.FromSeconds(10)))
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
