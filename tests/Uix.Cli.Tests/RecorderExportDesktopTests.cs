using System.Diagnostics;
using System.Text;
using Uix.Protocol.Dtos;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Python;

namespace Uix.Cli.Tests;

/// <summary>
/// AK-R4 (SPEC-PHASE5 §6.6): the code that <c>code.export</c> makes from recorded steps really runs – Python (<c>uix</c> from
/// <c>python/src</c>), C# (<c>Uix.Client</c>, a temporary project) and PowerShell 7 (the real <c>uix.exe</c>) – against a private
/// action daemon (<c>--no-hardware</c>, <c>--exit-with</c>, only the TestApps) and gives the WPF TestApp the same action log. The
/// steps contain hostile text (quotes, <c>$</c>, backticks, braces, typographic quotes) and a redacted password from
/// <c>UIX_SECRET_1</c>. <c>sendKeys</c> and non-plain clicks need hardware input (no semantic path in UIA), so they are covered by
/// the codegen snapshots only.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class RecorderExportDesktopTests : IDisposable
{
    private const string Wpf = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";
    private const string Secret = "Pa55-Export";
    private const string Hostile = "Grüße 'a' \"b\" $x `y {0} ‘q’ “z” \\ %PATH% $(Get-Date)";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "uix-recorder-export", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _resources = [];

    public RecorderExportDesktopTests()
    {
        Directory.CreateDirectory(_directory);
        CliDesktopTests.StopDaemon();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RecordedStep[] Steps() =>
    [
        new() { Id = 1, Kind = RecordedStepKind.Click, Selector = Wpf + "button[aid=\"InvokeButton\"]", Warnings = [] },
        new() { Id = 2, Kind = RecordedStepKind.Type, Selector = Wpf + "edit[aid=\"TextInput\"]", Text = Hostile, Warnings = [] },
        new() { Id = 3, Kind = RecordedStepKind.Type, Selector = Wpf + "edit[aid=\"PasswordInput\"]", Redacted = true, RedactedReason = "sensitive", Warnings = [] },
        new() { Id = 4, Kind = RecordedStepKind.Click, Selector = Wpf + "checkbox[aid=\"ToggleCheck\"]", Warnings = [] },
    ];

    [Fact]
    public async Task AK_R4_exported_python_csharp_and_powershell_reproduce_the_recording()
    {
        PythonRunner.Require();
        var daemon = Own(await ActionDaemon.StartAsync(_directory, "--allow-sensitive-input"));
        await using var client = await daemon.ConnectAsync();
        var logs = new Dictionary<CodeLanguage, IReadOnlyList<string>>();
        foreach (var language in new[] { CodeLanguage.Python, CodeLanguage.Csharp, CodeLanguage.Cli })
        {
            var export = await client.CodeExportAsync(new CodeExportParams { Steps = Steps(), Language = language, TimeoutMs = 10000 }, Ct);
            Assert.DoesNotContain(Secret, export.Code, StringComparison.Ordinal);
            Assert.Contains("UIX_SECRET_1", export.Code, StringComparison.Ordinal);

            var log = new ActionLogFile(Path.Combine(_directory, $"{language}.log"));
            using (var app = TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{log.Path}\""))
            {
                var environment = new Dictionary<string, string?>
                {
                    ["UIX_PIPE"] = daemon.Pipe,
                    ["UIX_EXE"] = RepoPaths.UixExe,
                    ["UIX_SECRET_1"] = Secret,
                };
                var (exit, output) = language switch
                {
                    CodeLanguage.Python => RunPython(export.Code, environment),
                    CodeLanguage.Csharp => RunCSharp(export.Code, environment),
                    _ => RunPowerShell(export.Code, environment),
                };
                Assert.True(exit == 0, $"{language} exited with {exit}:\n{output}\n--- code ---\n{export.Code}");
                Assert.DoesNotContain(Secret, output, StringComparison.Ordinal);
                await log.WaitForAsync("toggle ToggleCheck=True", TimeSpan.FromSeconds(10));
                var text = app.Window.FindFirstDescendant(cf => cf.ByAutomationId("TextInput"))!.Patterns.Value.Pattern.Value.Value;
                Assert.Equal(Hostile, text);
            }

            logs[language] = log.Lines();
        }

        string[] expected = ["ready", "click InvokeButton", $"password length {Secret.Length}", "toggle ToggleCheck=True"];
        foreach (var (language, lines) in logs)
        {
            Assert.True(expected.SequenceEqual(lines), $"{language}: {string.Join(" | ", lines)}");
        }

        Assert.DoesNotContain(Secret, daemon.Audit() + daemon.Log, StringComparison.Ordinal);
    }

    private (int Exit, string Output) RunPython(string code, Dictionary<string, string?> environment)
    {
        var script = Path.Combine(_directory, "recording.py");
        File.WriteAllText(script, code, new UTF8Encoding(false));
        var src = Path.Combine(PythonRunner.PackageDir, "src");
        var runner = $"import runpy, sys; sys.path.insert(0, {Quote(src)}); runpy.run_path({Quote(script)}, run_name='__main__')";
        var result = PythonRunner.Run(["-c", runner], environment, workingDirectory: _directory, timeout: TimeSpan.FromSeconds(90));
        return (result.Exit, result.Out + result.Err);

        static string Quote(string path) => "r'" + path + "'";
    }

    private (int Exit, string Output) RunCSharp(string code, Dictionary<string, string?> environment)
    {
        var project = Path.Combine(_directory, "csharp");
        Directory.CreateDirectory(project);
        var client = Path.Combine(RepoPaths.Root, "src", "Uix.Client", "Uix.Client.csproj");
        File.WriteAllText(Path.Combine(project, "Recording.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{client}" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(project, "Program.cs"), code, new UTF8Encoding(false));
        return RunProcess("dotnet", ["run", "--project", project, "-c", "Debug"], environment, TimeSpan.FromMinutes(4));
    }

    private (int Exit, string Output) RunPowerShell(string code, Dictionary<string, string?> environment)
    {
        var script = Path.Combine(_directory, "recording.ps1");
        File.WriteAllText(script, code, new UTF8Encoding(true));
        return RunProcess("pwsh", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script], environment, TimeSpan.FromSeconds(90));
    }

    private (int Exit, string Output) RunProcess(string exe, IEnumerable<string> args, Dictionary<string, string?> environment, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _directory,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // The test host's MSBuild/test variables must not leak into the child build.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
                     || k.StartsWith("VSTEST", StringComparison.OrdinalIgnoreCase) || k.StartsWith("TESTINGPLATFORM", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(key);
        }

        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return (-1, $"timeout\n{stdout.Result}\n{stderr.Result}");
        }

        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private T Own<T>(T resource)
        where T : IDisposable
    {
        _resources.Add(resource);
        return resource;
    }

    public void Dispose()
    {
        foreach (var resource in Enumerable.Reverse(_resources))
        {
            resource.Dispose();
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
