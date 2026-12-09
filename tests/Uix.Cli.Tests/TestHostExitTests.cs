using System.Diagnostics;
using Uix.Tests.Shared;

namespace Uix.Cli.Tests;

/// <summary>
/// The hard exit of the test hosts (<c>tests/Shared/TestHostExit.cs</c>, test hardening before S31): a real test host – here
/// <c>Uix.Driver.Uia.Tests</c>, which loads UI Automation in-process – must end promptly, keep the exit code of the test platform and
/// have written its output before it terminates itself. Started directly, the executable runs xUnit's in-process runner (Microsoft.Testing.
/// Platform only with <c>--server</c>, as <c>dotnet test</c> starts it); both return from <c>Main</c> the same way, and every
/// <c>dotnet test</c> run covers the MTP path.
/// </summary>
public sealed class TestHostExitTests
{
    private static string UiaTestsExe => Path.Combine(RepoPaths.Root, "artifacts", "bin", "Uix.Driver.Uia.Tests", RepoPaths.Pivot, "Uix.Driver.Uia.Tests.exe");

    [Theory]
    [InlineData("-class Uix.Driver.Uia.Tests.UiaGeneratorProfileTests", 0, @"Total: [1-9]\d*, Errors: 0, Failed: 0")] // tests ran and passed
    [InlineData("-no-such-option", 3, "unknown option")] // the runner's own non-zero exit code survives the hard exit
    public async Task A_test_host_ends_promptly_with_the_platforms_exit_code(string arguments, int expected, string printed)
    {
        if (!File.Exists(UiaTestsExe))
        {
            Assert.Skip($"{UiaTestsExe} is not built.");
        }

        // The host under test really has the hard exit compiled in (a stale build without it would pass the checks below as well).
        Assert.True(DefinesType(Path.ChangeExtension(UiaTestsExe, ".dll"), "Uix.Tests.Shared", "TestHostExit"));

        var start = new ProcessStartInfo(UiaTestsExe, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.Environment.Remove("UIX_TEST_NORMAL_EXIT");
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(limit.Token);

            var text = await output + await error;
            Assert.Equal(expected, process.ExitCode);
            Assert.Matches(printed, text); // written before the process terminated itself
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static bool DefinesType(string assembly, string @namespace, string name)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        return metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Any(t => metadata.GetString(t.Name) == name && metadata.GetString(t.Namespace) == @namespace);
    }
}
