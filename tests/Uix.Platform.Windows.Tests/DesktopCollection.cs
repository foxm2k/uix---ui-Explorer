namespace Uix.Platform.Windows.Tests;

/// <summary>Desktop tests share the real screen and must not run in parallel (see tests/Shared/TestSupport.cs).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DesktopCollection
{
    public const string Name = "Desktop";
}
