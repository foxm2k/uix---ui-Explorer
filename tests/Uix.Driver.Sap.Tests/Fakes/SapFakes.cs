using System.Collections.Concurrent;
using System.Globalization;
using Uix.Core.Drivers;
using Uix.Driver.Sap.Com;
using Uix.Platform.Windows;
using Uix.Tests.Shared;
using Uix.Tests.Shared.Sap;

namespace Uix.Driver.Sap.Tests.Fakes;

/// <summary>
/// <see cref="ISapGuiApi"/> over a <see cref="SapFakeWorld"/> (S30, logic tests without COM): references are numbers in a table of the
/// instance, every access is checked for its owner thread, and members land in the world's call log (allowlist contract).
/// </summary>
public sealed class FakeSapGuiApiFactory(SapFakeWorld world, string rotName = "SAPGUI") : ISapGuiApiFactory
{
    private readonly ConcurrentQueue<string> _violations = new();
    private int _rotLookups;

    public SapFakeWorld World { get; } = world;

    public string RotName { get; } = rotName;

    public ConcurrentQueue<FakeSapGuiApi> Created { get; } = new();

    /// <summary>Thread violations (a call or release on a thread that does not own the instance).</summary>
    public IReadOnlyList<string> Violations => [.. _violations];

    public int RotLookups => Volatile.Read(ref _rotLookups);

    /// <summary>Every late-bound access so far: ROT lookups plus member calls.</summary>
    public int TotalCalls => RotLookups + World.TotalCalls;

    /// <summary>A member that blocks for <see cref="DelayMs"/> before it runs (hang and watchdog tests).</summary>
    public string? DelayMember { get; set; }

    public int DelayMs { get; set; }

    /// <summary>Gives the ROT object out at all (SAP GUI with scripting registered).</summary>
    public bool RotPresent { get; set; } = true;

    public int LiveReferences => Created.Sum(a => a.LiveReferences);

    public ISapGuiApi Create()
    {
        var api = new FakeSapGuiApi(this);
        Created.Enqueue(api);
        return api;
    }

    internal void Violation(string text) => _violations.Enqueue(text);

    internal void RotLookup() => Interlocked.Increment(ref _rotLookups);
}

public sealed class FakeSapGuiApi(FakeSapGuiApiFactory factory) : ISapGuiApi
{
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly Dictionary<long, object> _objects = [];
    private long _next;

    public bool Disposed { get; private set; }

    public string Source => "fake";

    public int LiveReferences
    {
        get
        {
            lock (_objects)
            {
                return _objects.Count;
            }
        }
    }

    public IReadOnlyList<SapRef> FindRotObjects(IReadOnlyCollection<string> names)
    {
        Check("FindRotObjects");
        factory.RotLookup();
        return factory.RotPresent && names.Any(n => string.Equals(n.TrimStart('!'), factory.RotName, StringComparison.OrdinalIgnoreCase))
            ? [Add(factory.World.RotObject)]
            : [];
    }

    public SapValue Get(SapRef target, string member) => Run(member, () => factory.World.Get(Resolve(target), member));

    public SapValue Invoke(SapRef target, string member, IReadOnlyList<SapValue> arguments) =>
        Run(member, () => factory.World.Call(Resolve(target), member, [.. arguments.Select(ToObject)]));

    public void Put(SapRef target, string member, SapValue value) =>
        Run(member, () =>
        {
            factory.World.Put(Resolve(target), member, ToObject(value));
            return null;
        });

    public void Release(SapRef reference)
    {
        Check("Release");
        lock (_objects)
        {
            if (!_objects.Remove(reference.Value))
            {
                factory.Violation($"release of the unknown reference {reference}");
            }
        }
    }

    public void Dispose()
    {
        Check("Dispose");
        lock (_objects)
        {
            _objects.Clear();
        }

        Disposed = true;
    }

    private SapValue Run(string member, Func<object?> call)
    {
        Check(member);
        if (factory.DelayMember == member && factory.DelayMs > 0)
        {
            Thread.Sleep(factory.DelayMs);
        }

        try
        {
            return FromObject(call());
        }
        catch (SapFakeException ex)
        {
            throw new SapComException(member, ex.HResult32);
        }
    }

    private void Check(string what)
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            factory.Violation($"{what} on thread {Environment.CurrentManagedThreadId}, owner {_owner}");
        }

        if (Disposed)
        {
            factory.Violation($"{what} after Dispose");
        }
    }

    private object Resolve(SapRef reference)
    {
        lock (_objects)
        {
            return _objects.TryGetValue(reference.Value, out var target)
                ? target
                : throw new SapComException("resolve", SapFakeException.NotConnected);
        }
    }

    private SapRef Add(object target)
    {
        lock (_objects)
        {
            var id = ++_next;
            _objects[id] = target;
            return new SapRef(id);
        }
    }

    private SapValue FromObject(object? value) => value switch
    {
        null => SapValue.Empty,
        string s => SapValue.Of(s),
        bool b => SapValue.Of(b),
        int i => SapValue.Of(i),
        long l => SapValue.Of(l),
        _ => SapValue.Of(Add(value)),
    };

    private object? ToObject(SapValue value) => value.Kind switch
    {
        SapValueKind.String => value.String,
        SapValueKind.Int => checked((int)value.Int),
        SapValueKind.Bool => value.Bool,
        SapValueKind.Object => Resolve(value.Object),
        _ => null,
    };
}

/// <summary>Fake window facts: windows by handle with process, class, image, rectangle and probe answer.</summary>
public sealed class FakeSapPlatform : ISapWindowPlatform
{
    public sealed record Window(long Handle, int ProcessId, string ClassName, string Image, NodeBounds Bounds, bool TopLevel = true)
    {
        public WindowResponse Response { get; set; } = WindowResponse.Responsive;
    }

    public ConcurrentDictionary<long, Window> Windows { get; } = new();

    /// <summary>Order of <see cref="TopLevelWindows"/> (top first).</summary>
    public List<long> ZOrder { get; } = [];

    public int Pings;

    public Window Add(long handle, int processId, string className, string image, NodeBounds bounds, bool topLevel = true)
    {
        var window = new Window(handle, processId, className, image, bounds, topLevel);
        Windows[handle] = window;
        if (topLevel)
        {
            ZOrder.Add(handle);
        }

        return window;
    }

    public void Remove(long handle)
    {
        Windows.TryRemove(handle, out _);
        ZOrder.Remove(handle);
    }

    public IReadOnlyList<TopLevelWindow> TopLevelWindows() =>
        [.. ZOrder.Where(Windows.ContainsKey).Select(h => new TopLevelWindow((nint)h, Windows[h].ProcessId))];

    public (int ProcessId, string ClassName)? Describe(long window) =>
        Windows.TryGetValue(window, out var w) ? (w.ProcessId, w.ClassName) : null;

    public WindowResponse Ping(long window, TimeSpan timeout)
    {
        Interlocked.Increment(ref Pings);
        return Windows.TryGetValue(window, out var w) ? w.Response : WindowResponse.Gone;
    }

    public NodeBounds? WindowRect(long window) => Windows.TryGetValue(window, out var w) ? w.Bounds : null;

    public long RootWindowAt(int x, int y)
    {
        foreach (var handle in ZOrder)
        {
            if (Windows.TryGetValue(handle, out var w) && x >= w.Bounds.Left && x < w.Bounds.Right && y >= w.Bounds.Top && y < w.Bounds.Bottom)
            {
                return handle;
            }
        }

        return 0;
    }

    public string? ImageName(int processId) => Windows.Values.FirstOrDefault(w => w.ProcessId == processId)?.Image;
}

public sealed class FakeSapEnvironment : ISapEnvironment
{
    public bool Installed { get; set; } = true;

    public List<int> Processes { get; } = [];

    public SapScriptingSettings Settings { get; set; } = new(1, false, false);

    public int Reads;

    public bool IsInstalled()
    {
        Interlocked.Increment(ref Reads);
        return Installed;
    }

    public IReadOnlyList<int> RunningProcesses(IReadOnlyCollection<string> images)
    {
        Interlocked.Increment(ref Reads);
        return [.. Processes];
    }

    public SapScriptingSettings ReadScriptingSettings()
    {
        Interlocked.Increment(ref Reads);
        return Settings;
    }
}

/// <summary>
/// A complete SAP setup over fakes: SAP Logon (pid 4711) with the main window 0x5A10 at (100,100) 800×600 and the fake world; a UIA-like
/// host tree (desktop → window) and a driver registry with <c>uia</c> as default.
/// </summary>
public sealed class SapHarness : IDisposable
{
    public const long MainHwnd = 0x5A10;
    public const long ModalHwnd = 0x5A20;
    public const long DesktopHwnd = 0x10010;
    public const int Pid = 4711;

    public SapHarness(SapOptions? options = null, double coordinateScale = 1, NodeBounds? bounds = null)
    {
        var b = bounds ?? new NodeBounds(100, 100, 800, 600);
        World.CoordinateScale = coordinateScale;
        World.MainWindow.Handle = MainHwnd;
        World.MainWindow.WindowRect = () => (b.X, b.Y, b.Width, b.Height);
        Platform.Add(DesktopHwnd, 1, "#32769", "csrss.exe", new NodeBounds(0, 0, 3840, 2160), topLevel: false);
        Platform.Add(MainHwnd, Pid, "SAP_FRONTEND_SESSION", "saplogon.exe", b);
        Environment.Processes.Add(Pid);
        Factory = new FakeSapGuiApiFactory(World);
        Driver = new SapDriver(options ?? new SapOptions { StatusCacheTime = TimeSpan.Zero }, Factory, Environment, Platform);
        Window = new FakeNode("window", ("name", World.Title), ("class", "SAP_FRONTEND_SESSION"), ("process", "saplogon.exe"))
            .Hwnd(MainHwnd).At(b.X, b.Y, b.Width, b.Height);
        Desktop = new FakeNode("pane", ("name", "Desktop 1"), ("class", "#32769")).Hwnd(DesktopHwnd).Add(Window);
        Host = new FakeDriver(Desktop);
        Drivers = new DriverRegistry([Host, Driver], "uia");
    }

    public SapFakeWorld World { get; } = new();

    public FakeSapPlatform Platform { get; } = new();

    public FakeSapEnvironment Environment { get; } = new();

    public FakeSapGuiApiFactory Factory { get; }

    public SapDriver Driver { get; }

    public FakeNode Desktop { get; }

    public FakeNode Window { get; }

    public FakeDriver Host { get; }

    public DriverRegistry Drivers { get; }

    /// <summary>Opens the modal window <c>wnd[1]</c> as its own top-level window 0x5A20 at (300,300) 300×160 (on top).</summary>
    public FakeNode OpenModal()
    {
        var b = new NodeBounds(300, 300, 300, 160);
        World.OpenModal(ModalHwnd, () => (b.X, b.Y, b.Width, b.Height));
        Platform.Windows[ModalHwnd] = new FakeSapPlatform.Window(ModalHwnd, Pid, "SAP_FRONTEND_SESSION", "saplogon.exe", b);
        Platform.ZOrder.Insert(0, ModalHwnd);
        var modal = new FakeNode("window", ("name", "Confirm"), ("class", "SAP_FRONTEND_SESSION"), ("process", "saplogon.exe")).Hwnd(ModalHwnd).At(b.X, b.Y, b.Width, b.Height);
        Desktop.Add(modal);
        return modal;
    }

    public static string Hex(long value) => value.ToString("X", CultureInfo.InvariantCulture);

    public void Dispose() => Driver.Dispose();
}
