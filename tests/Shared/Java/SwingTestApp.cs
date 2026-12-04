using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Uix.Platform.Windows;

namespace Uix.Tests.Shared;

/// <summary>
/// The Swing TestApp (<c>tests/TestApps/Swing/UixSwingTestApp.java</c>, S17): compiled with the <c>javac</c> of the machine into
/// <c>artifacts/swing-testapp</c> at test time (tests skip without a JDK), started with the Access Bridge enabled for this JVM only
/// (<c>-Djavax.accessibility.assistive_technologies=…</c>; never <c>jabswitch</c>) and controlled over stdin (<c>bounds</c>,
/// <c>freeze</c>, <c>remove</c>). All stdio is redirected, so the JVM inherits no handle of the test host; it exits when stdin closes,
/// so a crashed test run leaves no JVM behind. Always dispose (<c>using</c>).
/// </summary>
internal sealed class SwingTestApp : IDisposable
{
    public const string BridgeProperty = "-Djavax.accessibility.assistive_technologies=com.sun.java.accessibility.AccessBridge";

    private static readonly Lazy<string?> s_jdk = new(FindJdk);
    private readonly Process _process;
    private readonly BlockingCollection<string> _lines = [];
    private readonly StringBuilder _errors = new();

    private SwingTestApp(Process process, string title)
    {
        _process = process;
        Title = title;
        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                _lines.CompleteAdding();
            }
            else if (!_lines.IsAddingCompleted)
            {
                _lines.Add(e.Data);
            }
        };
        _process.ErrorDataReceived += (_, e) =>
        {
            lock (_errors)
            {
                _errors.AppendLine(e.Data);
            }
        };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public string Title { get; }

    /// <summary>The <c>SunAwtFrame</c> of the app (set once it is shown).</summary>
    public long Window { get; private set; }

    /// <summary>Process that owns <see cref="Window"/>.</summary>
    public int ProcessId { get; private set; }

    /// <summary>The JDK <c>bin</c> folder with <c>java.exe</c> and <c>javac.exe</c>, or <c>null</c>.</summary>
    public static string? JdkBin => s_jdk.Value;

    /// <summary>The window selector of this instance.</summary>
    public string Selector => $"window[name=\"{Title}\"]";

    /// <summary>
    /// Whether <c>jabswitch -enable</c> switched the bridge on for every JVM of this user (only read): then a JVM "without the bridge"
    /// cannot be started, and the AK-J2 tests skip.
    /// </summary>
    public static bool BridgeEnabledForAllJvms
    {
        get
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".accessibility.properties");
            return File.Exists(file) && File.ReadLines(file).Select(l => l.Trim())
                .Any(l => !l.StartsWith('#') && l.StartsWith("assistive_technologies", StringComparison.Ordinal) && l.Contains("AccessBridge", StringComparison.Ordinal));
        }
    }

    /// <summary>Skips the test when there is no JDK or no 64-bit Access Bridge.</summary>
    public static void SkipUnlessAvailable()
    {
        if (JdkBin is null)
        {
            Assert.Skip("No JDK (javac + java) on PATH or in JAVA_HOME: the Swing TestApp cannot be built.");
        }

        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "WindowsAccessBridge-64.dll")) && Environment.GetEnvironmentVariable("JAVA_HOME") is null)
        {
            Assert.Skip("No WindowsAccessBridge-64.dll.");
        }
    }

    /// <param name="uiScale">Java's <c>sun.java2d.uiScale</c> (e.g. 1.5), <c>null</c> = the monitor's scale.</param>
    /// <param name="bridge">Whether this JVM enables the Access Bridge (false: AK-J2 diagnosis).</param>
    /// <param name="extra">More arguments of the app, e.g. <c>--actions --action-log PATH</c> (S21b).</param>
    public static SwingTestApp Launch(string? title = null, int x = 140, int y = 520, double? uiScale = null, bool bridge = true, IEnumerable<string>? extra = null)
    {
        SkipUnlessAvailable();
        var classes = Compile();
        title ??= $"Uix Swing TestApp {Guid.NewGuid().ToString("N")[..8]}";
        var start = new ProcessStartInfo(Path.Combine(JdkBin!, "java.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-Dstdout.encoding=UTF-8");
        start.ArgumentList.Add("-Dsun.stdout.encoding=UTF-8");
        if (bridge)
        {
            start.ArgumentList.Add(BridgeProperty);
        }

        if (uiScale is { } scale)
        {
            start.ArgumentList.Add("-Dsun.java2d.uiScale=" + scale.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var argument in new[] { "-cp", classes, "UixSwingTestApp", "--title", title, "--position", $"{x},{y}", "--topmost" }.Concat(extra ?? []))
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException("java did not start.");
        var app = new SwingTestApp(process, title);
        try
        {
            app.Expect("READY", TimeSpan.FromSeconds(30));
            app.FindWindow();
            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>Physical rectangles of every showing, named component as the app computes them (several per name possible).</summary>
    public IReadOnlyList<(string Name, ScreenRect Rect)> Bounds()
    {
        Send("bounds");
        var result = new List<(string, ScreenRect)>();
        foreach (var line in ReadUntil("END", TimeSpan.FromSeconds(10)))
        {
            var parts = line.Split('\t');
            if (parts.Length == 6 && parts[0] == "BOUNDS")
            {
                var n = parts[2..].Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                result.Add((parts[1], new ScreenRect(n[0], n[1], n[2], n[3])));
            }
        }

        return result;
    }

    /// <summary>Blocks the event dispatch thread for <paramref name="milliseconds"/>; returns once it is blocked.</summary>
    public void Freeze(int milliseconds)
    {
        Send($"freeze {milliseconds.ToString(CultureInfo.InvariantCulture)}");
        Expect("FROZEN", TimeSpan.FromSeconds(10));
    }

    /// <summary>The action log of an app started with <c>--actions</c> (stdin command <c>log</c>).</summary>
    public IReadOnlyList<string> ActionLog() =>
        [.. ReadLog()];

    private IEnumerable<string> ReadLog()
    {
        Send("log");
        return ReadUntil("END", TimeSpan.FromSeconds(10)).Where(l => l.StartsWith("LOG\t", StringComparison.Ordinal)).Select(l => l[4..]);
    }

    /// <summary>Waits until a frozen EDT runs again.</summary>
    public void WaitThawed(TimeSpan timeout) => Expect("THAWED", timeout);

    /// <summary>Removes the component with this accessible name from its container.</summary>
    public void Remove(string name)
    {
        Send($"remove {name}");
        Expect("REMOVED", TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.WriteLine("exit");
                _process.StandardInput.Flush();
                if (!_process.WaitForExit(5000))
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // gone
            }
        }

        _process.Dispose();
    }

    private void Send(string command)
    {
        _process.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
    }

    private void Expect(string line, TimeSpan timeout) => _ = ReadUntil(line, timeout);

    private List<string> ReadUntil(string end, TimeSpan timeout)
    {
        var lines = new List<string>();
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var left = timeout - sw.Elapsed;
            if (left <= TimeSpan.Zero || !_lines.TryTake(out var line, left))
            {
                string errors;
                lock (_errors)
                {
                    errors = _errors.ToString().Trim();
                }

                throw new TimeoutException($"Swing TestApp: no '{end}' within {timeout.TotalSeconds:0} s (exited: {_process.HasExited}). {errors}");
            }

            if (line == end)
            {
                return lines;
            }

            lines.Add(line);
        }
    }

    private void FindWindow()
    {
        // The launched java.exe owns the window (the javapath launcher is a link, not a separate process); the UIA name is the fallback.
        using var automation = new FlaUI.UIA3.UIA3Automation();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            foreach (var window in WindowProbe.TopLevelWindows())
            {
                if (WindowProbe.Describe(window.Handle) is not { ClassName: "SunAwtFrame" })
                {
                    continue;
                }

                if (window.ProcessId == _process.Id || TitleOf(automation, window.Handle) == Title)
                {
                    (Window, ProcessId) = (window.Handle, window.ProcessId);
                    return;
                }
            }

            Thread.Sleep(20);
        }

        throw new TimeoutException($"The Swing TestApp window '{Title}' did not appear.");
    }

    private static string? TitleOf(FlaUI.UIA3.UIA3Automation automation, nint window)
    {
        try
        {
            return automation.FromHandle(window).Name;
        }
        catch (Exception)
        {
            return null; // closed meanwhile
        }
    }

    /// <summary>Compiles the TestApp once per source version (cross-process mutex; the class file is newer than the source).</summary>
    private static string Compile()
    {
        var source = Path.Combine(RepoPaths.Root, "tests", "TestApps", "Swing", "UixSwingTestApp.java");
        var output = Path.Combine(RepoPaths.Root, "artifacts", "swing-testapp");
        var compiled = Path.Combine(output, "UixSwingTestApp.class");
        using var mutex = new Mutex(false, @"Local\Uix.SwingTestApp.Compile");
        try
        {
            mutex.WaitOne(TimeSpan.FromMinutes(2));
        }
        catch (AbandonedMutexException)
        {
            // the previous owner died; we own it now
        }

        try
        {
            if (File.Exists(compiled) && File.GetLastWriteTimeUtc(compiled) >= File.GetLastWriteTimeUtc(source))
            {
                return output;
            }

            Directory.CreateDirectory(output);
            var start = new ProcessStartInfo(Path.Combine(JdkBin!, "javac.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            foreach (var argument in new[] { "-encoding", "UTF-8", "--release", "17", "-d", output, source })
            {
                start.ArgumentList.Add(argument);
            }

            using var javac = Process.Start(start)!;
            javac.StandardInput.Close();
            var errors = javac.StandardError.ReadToEndAsync();
            var stdout = javac.StandardOutput.ReadToEndAsync();
            if (!javac.WaitForExit(120_000))
            {
                javac.Kill(entireProcessTree: true);
                throw new TimeoutException("javac did not finish within 2 minutes.");
            }

            if (javac.ExitCode != 0)
            {
                throw new InvalidOperationException($"javac failed ({javac.ExitCode}): {errors.Result}{stdout.Result}");
            }

            return output;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    /// <summary><c>javac.exe</c> next to a <c>java.exe</c>: PATH first (what a developer runs), then <c>JAVA_HOME\bin</c>.</summary>
    private static string? FindJdk()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home)
        {
            folders.Add(Path.Combine(home, "bin"));
        }

        foreach (var folder in folders)
        {
            try
            {
                var javac = Path.Combine(folder.Trim('"'), "javac.exe");
                if (File.Exists(javac) && File.Exists(Path.Combine(folder.Trim('"'), "java.exe")))
                {
                    return Path.GetDirectoryName(javac);
                }
            }
            catch (ArgumentException)
            {
                // malformed PATH entry
            }
        }

        return null;
    }
}
