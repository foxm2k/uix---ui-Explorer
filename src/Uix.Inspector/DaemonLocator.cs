namespace Uix.Inspector;

/// <summary>Finds <c>uix.exe</c> for the daemon auto-start.</summary>
internal static class DaemonLocator
{
    /// <summary>
    /// Candidates in order: <c>uix.exe</c> next to the Inspector (installed layout), then the build output of the
    /// repository (<c>artifacts/bin/Uix.Cli/&lt;pivot&gt;/uix.exe</c> next to <c>artifacts/bin/Uix.Inspector/&lt;pivot&gt;/</c>).
    /// </summary>
    public static IReadOnlyList<string> Candidates(string baseDirectory)
    {
        var dir = new DirectoryInfo(baseDirectory);
        var candidates = new List<string> { Path.Combine(dir.FullName, "uix.exe") };
        if (dir.Parent?.Parent is { } bin)
        {
            candidates.Add(Path.Combine(bin.FullName, "Uix.Cli", dir.Name, "uix.exe"));
        }

        return candidates;
    }

    /// <summary>The first existing candidate, or <c>null</c>.</summary>
    public static string? Find(string baseDirectory) => Candidates(baseDirectory).FirstOrDefault(File.Exists);
}
