using System.Text.RegularExpressions;
using Uix.Tests.Shared;

namespace Uix.Daemon.Tests;

/// <summary>
/// S27 (AK-R1): the hooks' test-marker mode (simulated input with <c>RecorderInputHooks.TestMarker</c> is recorded) exists only for the
/// in-process test daemon. No product code turns it on or sends the marker: <c>uix.exe</c> and the daemon must not know this mode.
/// </summary>
public sealed partial class RecorderTestMarkerSourceTests
{
    [Fact]
    public void Product_code_never_enables_the_test_marker()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(sources);
        foreach (var path in sources)
        {
            var text = File.ReadAllText(path);
            Assert.False(EnablesMarker().IsMatch(text), $"{path} turns the hooks' test-marker mode on");
            var name = Path.GetFileName(path);
            if (name is not ("RecorderInputHooks.cs" or "InputInjector.cs" or "WindowsRecorderPlatform.cs"))
            {
                Assert.DoesNotContain("TestMarker", text, StringComparison.Ordinal);
            }
        }
    }

    [GeneratedRegex(@"acceptTestMarker\s*:\s*true|InstallAsync\([^)]*,\s*true\s*\)|new\s+WindowsRecorderPlatform\([^)]*,\s*true\s*\)")]
    private static partial Regex EnablesMarker();
}
