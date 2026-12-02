using System.Diagnostics;

namespace Uix.Platform.Windows.Tests;

/// <summary>Polling helper (tests/Shared's version needs FlaUI, which this project does not reference).</summary>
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
