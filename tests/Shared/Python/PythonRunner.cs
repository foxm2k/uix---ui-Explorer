using System.Diagnostics;
using System.Text;

namespace Uix.Tests.Shared.Python;

/// <summary>Result of a Python process.</summary>
internal sealed record PythonResult(int Exit, string Out, string Err)
{
    public string Output => $"exit {Exit}\n--- stdout ---\n{Out}\n--- stderr ---\n{Err}";
}

/// <summary>
/// Finds a Python 3.11+ interpreter (<c>python</c> or <c>py -3</c> on PATH) and runs it like the S13 tests need it: UTF-8
/// mode (<c>-X utf8</c>), no <c>PYTHON*</c> variables (<c>-E</c>) and no user site-packages (<c>-s</c>).
/// </summary>
internal static class PythonRunner
{
    private static readonly Lazy<(string Exe, string[] Prefix)?> s_python = new(Find);

    /// <summary>Directory of the Python package (<c>python/</c>).</summary>
    public static string PackageDir => Path.Combine(RepoPaths.Root, "python");

    public static bool IsAvailable => s_python.Value is not null;

    /// <summary>Skips the current test if no Python 3.11+ is installed.</summary>
    public static void Require()
    {
        if (!IsAvailable)
        {
            Assert.Skip("Python 3.11+ is not installed (python / py -3 not found on PATH).");
        }
    }

    /// <summary>Skips the current test if <paramref name="module"/> cannot be imported.</summary>
    public static void RequireModule(string module)
    {
        Require();
        if (Run(["-c", $"import {module}"], timeout: TimeSpan.FromSeconds(60)).Exit != 0)
        {
            Assert.Skip($"The Python module '{module}' is not installed.");
        }
    }

    /// <summary>Runs the interpreter with <paramref name="args"/> (after the standard flags) in <see cref="PackageDir"/>.</summary>
    public static PythonResult Run(
        IEnumerable<string> args, IReadOnlyDictionary<string, string?>? environment = null, string? workingDirectory = null,
        TimeSpan? timeout = null, string? executable = null)
    {
        Require();
        var (exe, prefix) = executable is null ? s_python.Value!.Value : (executable, []);
        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? PackageDir,
        };

        // Test-only variables of an outer run must not leak into the child.
        foreach (var key in new[] { "UIX_PIPE", "UIX_EXE", "UIX_TEST_PIPE", "UIX_TEST_MUTE_PIPE", "UIX_TEST_SILENT_PIPE", "UIX_TEST_DESKTOP", "UIX_TEST_INSTALLED" })
        {
            start.Environment.Remove(key);
        }

        foreach (var (key, value) in environment ?? new Dictionary<string, string?>())
        {
            if (value is null)
            {
                start.Environment.Remove(key);
            }
            else
            {
                start.Environment[key] = value;
            }
        }

        foreach (var arg in prefix.Concat(["-X", "utf8", "-E", "-s"]).Concat(args))
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var limit = timeout ?? TimeSpan.FromSeconds(120);
        if (!process.WaitForExit(limit))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail($"python {string.Join(' ', args)} did not exit within {limit.TotalSeconds:0} s.\n{stdout.Result}\n{stderr.Result}");
        }

        return new PythonResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    /// <summary>
    /// Runs <c>python -m unittest -v</c> on the given test modules (e.g. <c>tests.test_types</c>) and asserts that all of them
    /// ran and passed – none may skip itself, so a missing environment variable cannot turn into a silent pass.
    /// </summary>
    public static PythonResult Unittest(IEnumerable<string> modules, IReadOnlyDictionary<string, string?>? environment = null,
        string? executable = null, TimeSpan? timeout = null)
    {
        var result = Run(["-m", "unittest", "-v", .. modules], environment, timeout: timeout, executable: executable);
        Assert.True(result.Exit == 0, result.Output);
        Assert.Matches(@"(?m)^OK\s*$", result.Err);
        Assert.DoesNotContain("skipped", result.Err, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    private static (string Exe, string[] Prefix)? Find()
    {
        foreach (var (exe, prefix) in new (string, string[])[] { ("python", []), ("py", ["-3"]) })
        {
            try
            {
                var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in prefix.Concat(["-c", "import sys; print(sys.version_info >= (3, 11))"]))
                {
                    start.ArgumentList.Add(arg);
                }

                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEnd();
                if (process.WaitForExit(TimeSpan.FromSeconds(30)) && process.ExitCode == 0 && output.Trim() == "True")
                {
                    return (exe, prefix);
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed
            }
        }

        return null;
    }
}
