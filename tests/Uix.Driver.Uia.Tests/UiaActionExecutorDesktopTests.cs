using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Driver.Uia.Tests;

/// <summary>
/// The UIA executor in-process against the WPF action window (<c>--actions</c>): the executor's own last line of defence for password
/// fields (review S21b, as for CDP/MSAA/Java) – a field the guard saw as normal is never typed into, and a password is never read to
/// append to it, even if a caller skipped the planner.
/// </summary>
[Trait("Category", "Desktop")]
[Collection(DesktopCollection.Name)]
public sealed class UiaActionExecutorDesktopTests : IDisposable
{
    private const string Window = "window[process=\"Uix.TestApp.Wpf.exe\"] >> ";

    private readonly string _log = Path.Combine(Path.GetTempPath(), $"uix-uia-action-{Guid.NewGuid():N}.log");
    private readonly TestAppSession _app;
    private readonly UiaDriver _driver = new();
    private readonly DriverRegistry _drivers;

    public UiaActionExecutorDesktopTests()
    {
        _app = TestAppSession.Launch(TestAppKind.Wpf, $"--actions --action-log \"{_log}\"");
        _drivers = new DriverRegistry([new UiaSelectorDriver(_driver)], UiaDriver.TechName);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_password_field_is_typed_into_only_as_the_guard_saw_it_and_never_read()
    {
        var password = await SingleAsync("edit[aid=\"PasswordInput\"]");
        var executor = new UiaActionExecutor(_driver);
        var plan = new ActionPlan(ActionMode.Semantic, "uia.setValue");

        // The guard treated the target as normal (Sensitive false): the field is a password field now → stale, nothing typed.
        await Assert.ThrowsAsync<ElementStaleException>(async () =>
            await executor.ExecuteAsync(password, new ActionRequest { Kind = ActionKind.Type, Text = "S3cr3t-Uia" }, plan, Ct));

        // Appending would read the password: refused before anything is sent.
        var append = await Assert.ThrowsAsync<ActionNotActionableException>(async () =>
            await executor.ExecuteAsync(password, new ActionRequest { Kind = ActionKind.Type, Text = "x", Replace = false, Sensitive = true }, plan, Ct));
        Assert.Equal("unsupported", append.Reason);
        Assert.DoesNotContain(Lines(), l => l.StartsWith("password", StringComparison.Ordinal));

        var typed = await executor.ExecuteAsync(password, new ActionRequest { Kind = ActionKind.Type, Text = "S3cr3t-Uia", Sensitive = true }, plan, Ct);
        Assert.Null(typed.Verified); // never read back
        await Wait.UntilAsync(() => Lines().Contains("password length 10"), TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        _driver.Dispose();
        _app.Dispose();
        try
        {
            File.Delete(_log);
        }
        catch (IOException)
        {
        }
    }

    private async Task<INode> SingleAsync(string segment)
    {
        var analysis = SelectorEngine.Analyze(Window + segment, _drivers);
        Assert.True(analysis.Ok, string.Join("; ", analysis.Diagnostics.Select(d => d.Message)));
        return Assert.Single((await SelectorMatcher.MatchAsync(analysis.Ast!, _drivers, cancellationToken: Ct)).Matches);
    }

    private IReadOnlyList<string> Lines()
    {
        try
        {
            using var stream = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException)
        {
            return [];
        }
    }
}
