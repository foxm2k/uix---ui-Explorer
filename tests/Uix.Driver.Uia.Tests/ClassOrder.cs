using Uix.Driver.Uia.Tests;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestClassOrderer(typeof(Uia2LastClassOrderer))]

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// Runs the test classes in a fixed order (by name) with <see cref="UiaAutomation2DesktopTests"/> last. Once the managed UIA2 client
/// (System.Windows.Automation) has run in a process, a later desktop-wide UIA3 search with a hung application took 8 s instead of
/// &lt; 2 s (<c>UiaSelectorDesktopTests.A_hung_app_is_skipped_…</c>). The daemon never mixes both (it uses either UIA3 or UIA2), but
/// xUnit's default order depends on the assembly path, so the suite was green in one checkout and red in another (found in S16).
/// </summary>
public sealed class Uia2LastClassOrderer : ITestClassOrderer
{
    public IReadOnlyCollection<TTestClass?> OrderTestClasses<TTestClass>(IReadOnlyCollection<TTestClass?> testClasses)
        where TTestClass : notnull, ITestClass =>
        testClasses
            .OrderBy(c => c?.TestClassName == typeof(UiaAutomation2DesktopTests).FullName ? 1 : 0)
            .ThenBy(c => c?.TestClassName, StringComparer.Ordinal)
            .ToArray();
}
