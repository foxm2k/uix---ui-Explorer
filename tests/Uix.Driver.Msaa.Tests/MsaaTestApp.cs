using Uix.Core.Drivers;
using Uix.Core.Selectors;
using Uix.Tests.Shared;

namespace Uix.Driver.Msaa.Tests;

/// <summary>The MSAA TestApp with its named control events (<c>hang</c>, <c>slow</c>, <c>remove</c>).</summary>
internal sealed class MsaaTestApp : IDisposable
{
    private readonly string _prefix;

    private MsaaTestApp(TestAppSession session, string prefix)
    {
        Session = session;
        _prefix = prefix;
        Window = session.Window.Properties.NativeWindowHandle.Value;
    }

    public TestAppSession Session { get; }

    public long Window { get; }

    public int ProcessId => Session.ProcessId;

    /// <summary>A UIA host element of the app's window (what the engine passes to <see cref="IDriver.AttachAsync"/>).</summary>
    public INode Host => new HostNode(Window);

    /// <param name="extraArguments">E.g. <c>--hang-ms 3000</c> or <c>--position x,y</c> for a second instance.</param>
    public static MsaaTestApp Launch(string? extraArguments = null)
    {
        var prefix = $"Uix.Test.Msaa.{Guid.NewGuid():N}";
        var session = TestAppSession.Launch(TestAppKind.Msaa, $"--events {prefix} {extraArguments}".TrimEnd());
        try
        {
            return new MsaaTestApp(session, prefix);
        }
        catch
        {
            session.Dispose(); // never leave the app behind: it inherited the test host's output handles
            throw;
        }
    }

    public void Signal(string name)
    {
        using var handle = EventWaitHandle.OpenExisting($"{_prefix}.{name}");
        handle.Set();
    }

    public static Segment Segment(string text) => SelectorParser.Parse("msaa::" + text).Ast!.Steps[0].Segment;

    public void Dispose() => Session.Dispose();

    private sealed class HostNode(long window) : INode
    {
        public string Tech => "uia";

        public string Role => "window";

        public string Identity => $"hwnd:{window:X}";

        public NodeBounds? Bounds => null;

        public bool IsOffscreen => false;

        public long NativeWindow => window;

        public string? GetAttribute(string key) => null;
    }
}
