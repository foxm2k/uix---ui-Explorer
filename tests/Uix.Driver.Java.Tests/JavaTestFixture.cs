using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Driver.Java.Tests.Fakes;
using Uix.Tests.Shared;

namespace Uix.Driver.Java.Tests;

/// <summary>
/// A <see cref="JavaDriver"/> over <see cref="FakeJab"/> and <see cref="FakeJavaHost"/> with short timings. The default window
/// <see cref="Window"/> (pid <see cref="Pid"/>, physical rectangle 100,100 400×300) shows a Swing-like tree:
/// <code>
/// frame "Fake App"
///   panel "Kunde"      > push button "Speichern", text (vname "Vorname:")
///   panel "Lieferant"  > push button "Speichern"
///   page tab list "Bereiche" > page tab "Allgemein" (header only) > panel > push button "Tief"
///                            > page tab "Erweitert" > panel (hidden) > toggle button "Details" (hidden)
/// </code>
/// </summary>
internal sealed class JavaTestFixture : IDisposable
{
    public const long Window = 0x100;
    public const int Pid = 4242;

    public JavaTestFixture(Func<JavaOptions, JavaOptions>? configure = null, bool addWindow = true, NodeBounds? rect = null)
    {
        Provider = new FakeJabProvider(Jab);
        var options = new JavaOptions
        {
            Provider = Provider,
            CallBudget = TimeSpan.FromMilliseconds(300),
            CallTimeout = TimeSpan.FromSeconds(3),
            SearchTimeout = TimeSpan.FromSeconds(5),
            HitTestTimeout = TimeSpan.FromSeconds(1),
            HandshakeTimeout = TimeSpan.FromMilliseconds(150),
            ReleaseDelay = TimeSpan.FromMilliseconds(50),
            UnpinnedLifetime = TimeSpan.FromMilliseconds(400),
            MaintenanceInterval = TimeSpan.FromMilliseconds(20),
            AccessibilityPropertiesPath = Path.Combine(Path.GetTempPath(), $"uix-no-such-{Guid.NewGuid():N}.properties"),
        };
        Options = configure?.Invoke(options) ?? options;
        if (addWindow)
        {
            Root = BuildTree();
            Host.AddWindow(Window, Pid, rect: rect ?? new NodeBounds(100, 100, 400, 300));
            Jab.AddWindow(Window, Root);
        }

        Driver = new JavaDriver(Options, Host);
        Driver.Log += Logs.Add;
    }

    public FakeJab Jab { get; } = new();

    public FakeJavaHost Host { get; } = new();

    public FakeJabProvider Provider { get; }

    public JavaOptions Options { get; }

    public JavaDriver Driver { get; }

    public FakeComponent Root { get; } = new("frame");

    public System.Collections.Concurrent.ConcurrentBag<string> Logs { get; } = [];

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Segment Segment(string text) => SelectorParser.Parse("java::" + text).Ast!.Steps[0].Segment;

    /// <summary>The driver's candidates (pre-filtered by role) with the segment's <c>=</c> filters applied, like the engine does.</summary>
    public async Task<IReadOnlyList<JavaNode>> FindAsync(string segment, Combinator combinator = Combinator.Descendant, INode? context = null)
    {
        var parsed = Segment(segment);
        var candidates = (await Driver.FindAsync(context ?? Driver.Root, parsed, combinator, Ct)).Candidates.Cast<JavaNode>();
        return candidates.Where(n => parsed.Filters.All(f => f.Op == FilterOp.Equals && n.GetAttribute(f.Key) == f.Value)).ToArray();
    }

    public async Task<JavaNode> SingleAsync(string segment) => Assert.Single(await FindAsync(segment));

    /// <summary>Waits until the call thread released every object that is not pinned (unpinned lifetime and release delay passed).</summary>
    public async Task SettleAsync()
    {
        await Task.Delay(Options.UnpinnedLifetime + Options.ReleaseDelay + TimeSpan.FromMilliseconds(100), Ct);
        await Wait.UntilAsync(() => Driver.Objects.Count == Driver.Objects.PinnedCount, TimeSpan.FromSeconds(5), "unpinned objects released");
    }

    /// <summary>Disposes the driver and checks the reference accounting of the whole test (CLAUDE.md invariant 15).</summary>
    public void AssertClean()
    {
        Driver.Dispose();
        Assert.Empty(Jab.Violations);
        Assert.Equal(0, Jab.LiveReferences);
        Assert.Equal(0, Driver.Diagnostics.LiveReferences);
        Assert.Equal(0, Driver.Diagnostics.WrongThreadCalls);
        if (Jab.Calls > 0)
        {
            var thread = Assert.Single(Jab.CallThreads);
            Assert.NotEqual(Jab.RunThread, thread);
        }
    }

    public void Dispose() => Driver.Dispose();

    /// <summary>Java coordinates; a window rectangle other than 100,100 400×300 makes them logical (calibration).</summary>
    private static FakeComponent BuildTree()
    {
        static FakeComponent C(string role, string? name, int x, int y, int w, int h, params FakeComponent[] children) =>
            new(role, name, x, y, w, h, children);
        var unnamed = C("text", null, 120, 170, 100, 20);
        unnamed.VirtualName = "Vorname:";
        var hiddenPanel = C("panel", null, 110, 262, 380, 100, C("toggle button", "Details", 120, 270, 60, 20));
        hiddenPanel.Showing = false;
        hiddenPanel.Children[0].Showing = false;
        return C("frame", "Fake App", 100, 100, 400, 300,
            C("panel", "Kunde", 110, 130, 180, 100, C("push button", "Speichern", 120, 140, 60, 20), unnamed),
            C("panel", "Lieferant", 300, 130, 180, 100, C("push button", "Speichern", 310, 140, 60, 20)),
            C("page tab list", "Bereiche", 110, 240, 380, 150,
                C("page tab", "Allgemein", 110, 240, 60, 20, C("panel", null, 110, 262, 380, 100, C("push button", "Tief", 120, 270, 50, 20))),
                C("page tab", "Erweitert", 180, 240, 60, 20, hiddenPanel)));
    }
}
