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

/// <summary>Launches the WPF TestApp (topmost) and tears it down again.</summary>
internal sealed class TestAppSession : IDisposable
{
    private readonly Application _app;
    private readonly UIA3Automation _automation = new();

    private TestAppSession(Application app, Window window)
    {
        _app = app;
        Window = window;
    }

    public Window Window { get; private set; }

    public int ProcessId => _app.ProcessId;

    public static TestAppSession Launch()
    {
        var exe = RepoPaths.TestAppWpfExe;
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("TestApp not built", exe);
        }

        var app = Application.Launch(new ProcessStartInfo(exe, "--topmost --position 140,140"));
        var session = new TestAppSession(app, null!);
        session.Window = app.GetMainWindow(session._automation, TimeSpan.FromSeconds(20))
            ?? throw new InvalidOperationException("TestApp window did not appear.");
        return session;
    }

    public ScreenRect BoundsOf(string automationId) =>
        ToRect(Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId))
            ?? throw new InvalidOperationException($"'{automationId}' not found in TestApp."));

    public ScreenRect BoundsOfName(string name) =>
        ToRect(Window.FindFirstDescendant(cf => cf.ByName(name))
            ?? throw new InvalidOperationException($"'{name}' not found in TestApp."));

    private static ScreenRect ToRect(AutomationElement element)
    {
        var r = element.BoundingRectangle;
        return new ScreenRect(r.X, r.Y, r.Width, r.Height);
    }

    public void Dispose()
    {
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

        _app.Dispose();
        _automation.Dispose();
    }
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null, string? because = null)
    {
        var sw = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (sw.Elapsed > limit)
            {
                Assert.Fail($"Condition not met within {limit.TotalSeconds:0.#}s{(because is null ? "" : ": " + because)}.");
            }

            await Task.Delay(10);
        }
    }
}
