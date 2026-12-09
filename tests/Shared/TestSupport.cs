using System.Diagnostics;
using System.Runtime.CompilerServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Platform.Windows;

namespace Uix.Tests.Shared;

internal static class TestModule
{
    [ModuleInitializer]
    internal static void Initialize() =>
        // Same coordinate space as the daemon (physical pixels); must run before any window exists.
        DpiAwareness.EnsurePerMonitorV2();
}

internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    /// <summary>Artifacts pivot of the running tests ("debug" or "release").</summary>
    public static string Pivot { get; } =
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";

    public static string TestAppWpfExe => Path.Combine(Root, "artifacts", "bin", "Uix.TestApp.Wpf", Pivot, "Uix.TestApp.Wpf.exe");

    public static string UixExe => Path.Combine(Root, "artifacts", "bin", "Uix.Cli", Pivot, "uix.exe");

    public static string TestAppWinFormsExe => Path.Combine(Root, "artifacts", "bin", "Uix.TestApp.WinForms", Pivot, "Uix.TestApp.WinForms.exe");

    public static string TestAppMsaaExe => Path.Combine(Root, "artifacts", "bin", "Uix.TestApp.Msaa", Pivot, "Uix.TestApp.Msaa.exe");

    public static string TestAppSapExe => Path.Combine(Root, "artifacts", "bin", "Uix.TestApp.Sap", Pivot, "Uix.TestApp.Sap.exe");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
    }
}

internal enum TestAppKind
{
    Wpf,
    WinForms,

    /// <summary>Raw Win32 window with its own MSAA/IA2 server (S16).</summary>
    Msaa,
}

/// <summary>Launches a TestApp (topmost) and tears it down again.</summary>
internal sealed class TestAppSession : IDisposable
{
    private readonly Application _app;
    private readonly UIA3Automation _automation = new();
    private bool _closed;

    private TestAppSession(Application app, Window window)
    {
        _app = app;
        ProcessId = app.ProcessId;
        Window = window;
    }

    public Window Window { get; private set; }

    public int ProcessId { get; }

    /// <param name="extraArguments">Appended to the command line, e.g. <c>--hang-event …</c> (WPF) or <c>--events …</c> (MSAA).</param>
    public static TestAppSession Launch(TestAppKind kind = TestAppKind.Wpf, string? extraArguments = null)
    {
        var (exe, arguments) = kind switch
        {
            TestAppKind.WinForms => (RepoPaths.TestAppWinFormsExe, "--topmost --position 700,140"),
            TestAppKind.Msaa => (RepoPaths.TestAppMsaaExe, "--topmost --position 1240,140"),
            _ => (RepoPaths.TestAppWpfExe, "--topmost --position 140,140"),
        };
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("TestApp not built", exe);
        }

        var app = Application.Launch(new ProcessStartInfo(exe, $"{arguments} {extraArguments}".TrimEnd()));
        var session = new TestAppSession(app, null!);
        session.Window = app.GetMainWindow(session._automation, TimeSpan.FromSeconds(20))
            ?? throw new InvalidOperationException("TestApp window did not appear.");
        return session;
    }

    public ScreenRect BoundsOf(string automationId) => ToRect(ElementOf(automationId));

    /// <summary>The element in the test's own UIA instance (not the driver's).</summary>
    public AutomationElement ElementOf(string automationId) =>
        Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId))
        ?? throw new InvalidOperationException($"'{automationId}' not found in TestApp.");

    public ScreenRect BoundsOfName(string name) =>
        ToRect(Window.FindFirstDescendant(cf => cf.ByName(name))
            ?? throw new InvalidOperationException($"'{name}' not found in TestApp."));

    private static ScreenRect ToRect(AutomationElement element)
    {
        var r = element.BoundingRectangle;
        return new ScreenRect(r.X, r.Y, r.Width, r.Height);
    }

    /// <summary>Closes the app and waits until its process has exited (idempotent).</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        try
        {
            _app.Close();
            if (!_app.HasExited)
            {
                _app.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // already gone
        }

        try
        {
            using var process = Process.GetProcessById(ProcessId);
            process.WaitForExit(TimeSpan.FromSeconds(10));
        }
        catch (ArgumentException)
        {
            // already gone
        }
    }

    public void Dispose()
    {
        Close();
        _app.Dispose();
        _automation.Dispose();
    }
}

internal static class Wait
{
    public static Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null, string? because = null) =>
        UntilAsync(condition, timeout, because is null ? null : () => because);

    /// <param name="because">Built only at the timeout, so it can show the state at that moment (e.g. a log read after the wait).</param>
    public static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout, Func<string>? because)
    {
        var sw = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (sw.Elapsed > limit)
            {
                Assert.Fail($"Condition not met within {limit.TotalSeconds:0.#}s{(because is null ? "" : ": " + because())}.");
            }

            await Task.Delay(10);
        }
    }
}

/// <summary>
/// Desktop tests share the real screen (topmost TestApps, overlays, the mouse position) and must never run in parallel
/// with each other. Across test projects use <c>dotnet test --max-parallel-test-modules 1</c>.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DesktopCollection
{
    public const string Name = "Desktop";
}
