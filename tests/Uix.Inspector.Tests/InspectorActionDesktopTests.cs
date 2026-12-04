using System.Diagnostics;
using System.Globalization;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>
/// S23 (SPEC-PHASE4 §11, AK-I1): the "Test action" panel of the real <c>Uix.Inspector.exe</c> against real private daemons
/// (<c>uix daemon --pipe … --exit-with &lt;test host&gt;</c>, never the session's daemon) and the action window of the WPF
/// TestApp: a dry run on a read-only daemon reports <c>actionsDisabled</c> and Execute stays disabled; on a daemon with
/// <c>--allow-actions --no-hardware</c> dry run and execution of invoke and type work (checked through the TestApp's action log
/// and its text box), errors show their reason, and the typed text appears nowhere in the Inspector (invariant 19). Only the
/// Inspector window is operated, via UIA patterns; nothing moves the mouse.
/// </summary>
public sealed partial class InspectorDesktopTests
{
    private const string WpfActions = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string ActionSecret = "Insp3ctor-S3cret-42";

    [Fact]
    public async Task Test_action_dry_run_against_a_read_only_daemon()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        var directory = NewTempDirectory();
        var log = Path.Combine(directory, "wpf-actions.log");
        using var app = TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log}\"");
        using var daemon = await PrivateDaemon.StartAsync(directory, actions: false);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.Pipe]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Connected", "status", TimeSpan.FromSeconds(30));
            await WaitForTextAsync(window, "Read-only daemon", "policy badge of the read-only daemon");
            await WaitForTextAsync(window, "Execute needs a daemon started with uix daemon --allow-actions", "start command", substring: true);

            await SetEditorTextAsync(window, WpfActions + "button[aid=\"InvokeButton\"]");
            var execute = await WaitForButtonAsync(window, "Execute");
            Assert.False(execute.IsEnabled, "Execute must be disabled on a read-only daemon");
            await WaitForTextAsync(window, "Execute is off: the daemon is read-only (Dry run works).", "reason under the buttons");

            Invoke(await WaitForButtonAsync(window, "Dry run"));
            await WaitForTextAsync(window, "Dry run of click – nothing was done", "dry-run headline");
            await WaitForTextAsync(window, "Policy: actionsDisabled – the real action would be refused", "policy of the dry run");
            await WaitForTextAsync(window, "unique: ok", "checks of the dry run");
            await WaitForTextAsync(window, "Target: button · Invoke me (e:", "resolved target", substring: true);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.DoesNotContain("click InvokeButton", ReadLines(log));
            Assert.False(execute.IsEnabled, "Execute stays disabled after the dry run");
        }
        finally
        {
            KillTree(process);
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task Test_action_executes_against_an_enabled_daemon()
    {
        Assert.True(File.Exists(InspectorExe), $"Inspector not built: {InspectorExe}");
        var directory = NewTempDirectory();
        var log = Path.Combine(directory, "wpf-actions.log");
        using var app = TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log}\"");
        using var daemon = await PrivateDaemon.StartAsync(directory, actions: true);
        using var process = Process.Start(new ProcessStartInfo(InspectorExe, ["--pipe", daemon.Pipe]) { UseShellExecute = false })!;
        using var automation = new UIA3Automation();
        try
        {
            var window = await WaitForAsync(() => FindWindow(automation, process.Id), TimeSpan.FromSeconds(30), "Inspector window");
            await WaitForTextAsync(window, "Connected", "status", TimeSpan.FromSeconds(30));
            await WaitForTextAsync(window, "Actions enabled", "policy badge of the enabled daemon");
            await WaitForTextAsync(window, "Actions enabled for Uix.TestApp.Wpf.exe · modes semantic", "policy line", substring: true);

            // invoke: a dry run does nothing, Execute invokes the button once.
            await SetEditorTextAsync(window, WpfActions + "button[aid=\"InvokeButton\"]");
            SelectOption(window, "Action", "invoke");
            Invoke(await WaitForButtonAsync(window, "Dry run"));
            await WaitForTextAsync(window, "Dry run of invoke – nothing was done", "dry-run headline");
            await WaitForTextAsync(window, "Policy: allowed", "policy of the dry run");
            await WaitForTextAsync(window, "Would use semantic · uia.invoke · waited ", "plan of the dry run", substring: true);
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.DoesNotContain("click InvokeButton", ReadLines(log));

            var execute = await WaitForButtonAsync(window, "Execute");
            await Wait.UntilAsync(() => execute.IsEnabled, TimeSpan.FromSeconds(10), "Execute enabled on the enabled daemon");
            Invoke(execute);
            await WaitForTextAsync(window, "Invoke executed", "result of the execution");
            await Wait.UntilAsync(() => ReadLines(log).Contains("click InvokeButton"), TimeSpan.FromSeconds(10), "the TestApp's action log");
            Assert.Single(ReadLines(log), l => l == "click InvokeButton");

            // type: the text goes in through the masked field and appears nowhere else in the Inspector.
            await SetEditorTextAfterActionAsync(window, WpfActions + "edit[aid=\"TextInput\"]");
            SelectOption(window, "Action", "type");
            var field = await WaitForAsync(() => window.FindFirstDescendant(cf => cf.ByName("Text to type")), TimeSpan.FromSeconds(10), "text field");
            Assert.True(field.Properties.IsPassword.ValueOrDefault, "the text field is masked by default");
            window.Focus();
            field.Focus();
            field.Patterns.Value.Pattern.SetValue(ActionSecret);
            await Wait.UntilAsync(() => execute.IsEnabled, TimeSpan.FromSeconds(10), "Execute enabled once the text is set");
            Invoke(execute);
            await WaitForTextAsync(window, "Type executed · verified", "result of type");
            Assert.Equal(ActionSecret, app.ElementOf("TextInput").Patterns.Value.Pattern.Value.Value);
            Assert.DoesNotContain(window.FindAllDescendants(), e => SafeName(e).Contains(ActionSecret, StringComparison.Ordinal));

            // Errors: two matches (NotActionable ambiguous with the matches), and the sensitive field (ActionDenied).
            await SetEditorTextAfterActionAsync(window, WpfActions + "button[name=\"Doppelt\"]");
            SelectOption(window, "Action", "invoke");
            Invoke(execute);
            await WaitForTextAsync(window, "Invoke failed: NotActionable (ambiguous (2 matches)", "ambiguous error", substring: true);
            await WaitForTextAsync(window, "button · Doppelt (e:", "a match of the ambiguous selector", substring: true);

            await SetEditorTextAfterActionAsync(window, WpfActions + "edit[aid=\"PasswordInput\"]");
            SelectOption(window, "Action", "type");
            Invoke(execute);
            await WaitForTextAsync(window, "Type failed: ActionDenied (sensitiveTarget", "sensitive target refused", substring: true);
            Assert.DoesNotContain(ReadLines(log), l => l.StartsWith("password", StringComparison.Ordinal));

            Assert.DoesNotContain(window.FindAllDescendants(), e => SafeName(e).Contains(ActionSecret, StringComparison.Ordinal));
            Assert.DoesNotContain(ActionSecret, daemon.Audit(), StringComparison.Ordinal);
            Assert.DoesNotContain(ActionSecret, daemon.Log, StringComparison.Ordinal);
            Assert.Contains("\"method\":\"action.invoke\"", daemon.Audit(), StringComparison.Ordinal);
        }
        finally
        {
            KillTree(process);
            TryDelete(directory);
        }
    }

    /// <summary>
    /// A UIA pattern call on the TestApp makes Windows activate its window (S20); Chromium applies a UIA <c>SetValue</c> only to the
    /// focused editor of the active window. So the Inspector window is focused first (UIA <c>SetFocus</c>), and the edit is retried.
    /// </summary>
    private static async Task SetEditorTextAfterActionAsync(Window window, string text)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                window.Focus();
                await SetEditorTextAsync(window, text);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is Xunit.Sdk.XunitException or System.Runtime.InteropServices.COMException)
            {
                TestContext.Current.SendDiagnosticMessage($"editor edit after an action, attempt {attempt}: {ex.Message}");
            }
        }
    }

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Properties.Name.ValueOrDefault ?? "";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return "";
        }
    }

    private static IReadOnlyList<string> ReadLines(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "uix-inspector-actions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // a TestApp may still hold its log for a moment; the temp folder is cleaned up later
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void KillTree(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }
    }

    /// <summary>
    /// A real <c>uix.exe daemon</c> on a private pipe with <c>--exit-with</c> the test host (SPEC-PHASE4 §14): read-only, or with
    /// actions for the WPF TestApp only and without hardware input (<c>--no-hardware</c>), audit log in the test's folder.
    /// </summary>
    private sealed class PrivateDaemon : IDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _log = new();

        private PrivateDaemon(string pipe, string auditPath, Process process)
        {
            Pipe = pipe;
            AuditPath = auditPath;
            _process = process;
        }

        public string Pipe { get; }

        public string AuditPath { get; }

        public string Log
        {
            get
            {
                lock (_log)
                {
                    return _log.ToString();
                }
            }
        }

        public static async Task<PrivateDaemon> StartAsync(string directory, bool actions)
        {
            var pipe = $"uix.test.{Guid.NewGuid():N}";
            var audit = Path.Combine(directory, "actions.log");
            var start = new ProcessStartInfo(RepoPaths.UixExe)
            {
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            string[] args = ["daemon", "--pipe", pipe, "--exit-with", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)];
            if (actions)
            {
                args = [.. args, "--allow-actions", "--allow-process", "Uix.TestApp.Wpf.exe", "--no-hardware", "--audit-log", audit];
            }

            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            var daemon = new PrivateDaemon(pipe, audit, Process.Start(start)!);
            daemon._process.ErrorDataReceived += (_, e) =>
            {
                lock (daemon._log)
                {
                    daemon._log.AppendLine(e.Data);
                }
            };
            daemon._process.BeginErrorReadLine();
            var deadline = Stopwatch.StartNew();
            while (RunUix("status", "--pipe", pipe) != 0)
            {
                Assert.False(daemon._process.HasExited, "the private daemon ended: " + daemon.Log);
                Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(20), "the private daemon did not come up");
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            return daemon;
        }

        public string Audit()
        {
            using var stream = new FileStream(AuditPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit(5000);
            }

            _process.Dispose();
        }
    }
}
