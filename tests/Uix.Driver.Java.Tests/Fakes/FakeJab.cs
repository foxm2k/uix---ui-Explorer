using System.Collections.Concurrent;
using Uix.Core.Drivers;
using Uix.Driver.Java.Jab;

namespace Uix.Driver.Java.Tests.Fakes;

/// <summary>A Swing component of the fake JVM.</summary>
internal sealed class FakeComponent
{
    public FakeComponent(string role, string? name = null, int x = 0, int y = 0, int width = 10, int height = 10, params FakeComponent[] children)
    {
        RoleEnUs = role;
        Name = name ?? "";
        (X, Y, Width, Height) = (x, y, width, height);
        foreach (var child in children)
        {
            Add(child);
        }
    }

    public string RoleEnUs { get; }

    public string Name { get; set; }

    public string Description { get; set; } = "";

    public string? VirtualName { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public bool Showing { get; set; } = true;

    /// <summary>Every call hands out a new Java object for it (Swing's list/table cells): <c>isSameObject</c> only for the same reference.</summary>
    public bool FreshObjects { get; set; }

    public FakeComponent? Parent { get; private set; }

    public List<FakeComponent> Children { get; } = [];

    /// <summary>Set for the root context of a top-level window.</summary>
    public long Window { get; set; }

    public FakeComponent Add(FakeComponent child, int? index = null)
    {
        child.Parent = this;
        Children.Insert(index ?? Children.Count, child);
        return this;
    }

    /// <summary>Removes the component from its container (it keeps living, like a removed Swing component).</summary>
    public void Detach()
    {
        Parent?.Children.Remove(this);
        Parent = null;
    }

    public FakeComponent Find(string name) =>
        Name == name ? this : Children.Select(c => c.TryFind(name)).FirstOrDefault(c => c is not null) ?? throw new KeyNotFoundException(name);

    private FakeComponent? TryFind(string name)
    {
        try
        {
            return Find(name);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    public override string ToString() => $"{RoleEnUs} '{Name}'";
}

/// <summary>
/// A scripted Java Access Bridge with strict reference accounting (CLAUDE.md invariant 15): every returned <c>JOBJECT64</c> is a new,
/// unique number; using a reference that was released (or never issued), releasing one twice and calls from a second thread are
/// recorded as <see cref="Violations"/>. <see cref="Freeze"/> blocks every call like a blocked event dispatch thread.
/// </summary>
internal sealed class FakeJab : IJabApi
{
    private readonly ConcurrentDictionary<long, (int Vm, FakeComponent Component)> _live = new();
    private readonly ConcurrentDictionary<long, byte> _released = new();
    private readonly ConcurrentDictionary<long, FakeComponent> _windows = new();
    private readonly ConcurrentDictionary<long, int> _windowVm = new();
    private readonly ConcurrentQueue<string> _violations = new();
    private readonly ConcurrentDictionary<int, byte> _callThreads = new();
    private readonly ManualResetEventSlim _open = new(true);
    private long _next = 0x1000;
    private long _issued;
    private long _calls;
    private long _isSameCalls;
    private long _runAt;

    public string Source => "fake";

    /// <summary>Thread of <see cref="Run"/> (the pump thread).</summary>
    public int RunThread { get; private set; }

    /// <summary>Threads that made the other calls (must be exactly one: the call thread).</summary>
    public IReadOnlyCollection<int> CallThreads => _callThreads.Keys.ToArray();

    public IReadOnlyCollection<string> Violations => _violations.ToArray();

    /// <summary>References issued and not released.</summary>
    public int LiveReferences => _live.Count;

    public long IssuedReferences => Interlocked.Read(ref _issued);

    public long Calls => Interlocked.Read(ref _calls);

    public long IsSameCalls => Interlocked.Read(ref _isSameCalls);

    /// <summary>Blocks <see cref="Run"/> until set (a slow bridge start).</summary>
    public ManualResetEventSlim RunGate { get; } = new(true);

    /// <summary><c>isJavaWindow</c> answers true only this long after <see cref="Run"/> (the JVM's hello).</summary>
    public TimeSpan HandshakeDelay { get; set; }

    /// <summary><c>getAccessibleContextAt</c> answers with the root (like a Swing JVM whose mouse never was at the point).</summary>
    public bool AtAnswersRoot { get; set; }

    /// <summary>Optional delay per call (makes concurrent releases overlap running jobs).</summary>
    public TimeSpan CallDelay { get; set; }

    /// <summary>A top-level window of a JVM with the bridge enabled; <paramref name="vm"/> identifies the JVM.</summary>
    public void AddWindow(long window, FakeComponent root, int vm = 7)
    {
        root.Window = window;
        _windows[window] = root;
        _windowVm[window] = vm;
    }

    public void RemoveWindow(long window) => _windows.TryRemove(window, out _);

    /// <summary>Blocks every call until <see cref="Thaw"/> (a frozen event dispatch thread).</summary>
    public void Freeze() => _open.Reset();

    public void Thaw() => _open.Set();

    public void Run()
    {
        RunGate.Wait();
        RunThread = Environment.CurrentManagedThreadId;
        Interlocked.Exchange(ref _runAt, Environment.TickCount64);
    }

    public bool IsJavaWindow(long window)
    {
        Enter();
        return _windows.ContainsKey(window) && Environment.TickCount64 - Interlocked.Read(ref _runAt) >= HandshakeDelay.TotalMilliseconds;
    }

    public bool GetContextFromHwnd(long window, out int vmId, out long context)
    {
        Enter();
        (vmId, context) = (0, 0);
        if (!_windows.TryGetValue(window, out var root))
        {
            return false;
        }

        vmId = _windowVm[window];
        context = Issue(vmId, root);
        return true;
    }

    public long GetHwndFromContext(int vmId, long context)
    {
        Enter();
        return Use(vmId, context) is { Parent: null } top && _windows.ContainsKey(top.Window) ? top.Window : 0;
    }

    public bool GetContextAt(int vmId, long parent, int x, int y, out long context)
    {
        Enter();
        context = 0;
        if (Use(vmId, parent) is not { } start)
        {
            return false;
        }

        var current = start;
        while (!AtAnswersRoot && current.Children.FirstOrDefault(c => c.Showing && x >= c.X && x < c.X + c.Width && y >= c.Y && y < c.Y + c.Height) is { } child)
        {
            current = child;
        }

        context = Issue(vmId, current);
        return true;
    }

    public bool GetContextInfo(int vmId, long context, out JabContextInfo info)
    {
        Enter();
        if (Use(vmId, context) is not { } c)
        {
            info = null!;
            return false;
        }

        var states = c.Showing ? "enabled,focusable,visible,showing" : "enabled,focusable";
        info = new JabContextInfo(
            c.Name, c.Description, c.RoleEnUs + " (de)", c.RoleEnUs, states + " (de)", states, c.Parent?.Children.IndexOf(c) ?? -1,
            c.Children.Count, c.X, c.Y, c.Width, c.Height, Component: true, Action: c.RoleEnUs == "push button", Selection: false, Text: false);
        return true;
    }

    public long GetChild(int vmId, long context, int index)
    {
        Enter();
        return Use(vmId, context) is { } c && index >= 0 && index < c.Children.Count ? Issue(vmId, c.Children[index]) : 0;
    }

    public long GetParent(int vmId, long context)
    {
        Enter();
        return Use(vmId, context) is { Parent: { } parent } ? Issue(vmId, parent) : 0;
    }

    public bool IsSameObject(int vmId, long first, long second)
    {
        Enter();
        Interlocked.Increment(ref _isSameCalls);
        var a = Use(vmId, first);
        var b = Use(vmId, second);
        return a is not null && ReferenceEquals(a, b) && (!a.FreshObjects || first == second);
    }

    public string? GetVirtualName(int vmId, long context)
    {
        Enter();
        return Use(vmId, context) is { } c ? c.VirtualName ?? (c.Name.Length > 0 ? c.Name : null) : null;
    }

    public bool GetVersionInfo(int vmId, out JabVersionInfo info)
    {
        Enter();
        info = new JabVersionInfo("23.0.1", "23.0.1", "23.0.1", "23.0.1");
        return true;
    }

    public void Release(int vmId, long javaObject)
    {
        Enter();
        if (_live.TryRemove(javaObject, out var entry))
        {
            if (entry.Vm != vmId)
            {
                _violations.Enqueue($"release of 0x{javaObject:X} with vm {vmId}, issued for vm {entry.Vm}");
            }

            _released[javaObject] = 0;
        }
        else
        {
            _violations.Enqueue(_released.ContainsKey(javaObject) ? $"double release of 0x{javaObject:X}" : $"release of unknown 0x{javaObject:X}");
        }
    }

    private void Enter()
    {
        _callThreads[Environment.CurrentManagedThreadId] = 0;
        Interlocked.Increment(ref _calls);
        _open.Wait();
        if (CallDelay > TimeSpan.Zero)
        {
            Thread.Sleep(CallDelay);
        }
    }

    private long Issue(int vm, FakeComponent component)
    {
        var reference = Interlocked.Increment(ref _next);
        _live[reference] = (vm, component);
        Interlocked.Increment(ref _issued);
        return reference;
    }

    private FakeComponent? Use(int vm, long reference)
    {
        if (_live.TryGetValue(reference, out var entry))
        {
            return entry.Vm == vm ? entry.Component : null;
        }

        _violations.Enqueue(_released.ContainsKey(reference) ? $"use after release of 0x{reference:X}" : $"use of unknown 0x{reference:X}");
        return null;
    }
}

/// <summary>Provider for tests: a fake bridge, a missing DLL (<c>path: null</c>) or a load error.</summary>
internal sealed class FakeJabProvider(IJabApi? api, string? path = @"C:\fake\WindowsAccessBridge-64.dll", string? loadError = null) : IJabProvider
{
    public int Loads { get; private set; }

    public string? Locate() => path;

    public IJabApi Load(string located)
    {
        Loads++;
        return loadError is not null ? throw new JabLoadException(loadError) : api!;
    }
}

/// <summary>Scripted Win32 facts: windows with process, class and rectangle; 32-bit processes.</summary>
internal sealed class FakeJavaHost : IJavaHost
{
    private readonly ConcurrentDictionary<long, JavaWindowFacts> _windows = new();
    private readonly ConcurrentDictionary<int, bool> _wow64 = new();

    public JavaWindowFacts AddWindow(long handle, int processId, string className = "SunAwtFrame", NodeBounds? rect = null, bool topLevel = true)
    {
        var facts = new JavaWindowFacts(handle, processId, className, topLevel, rect ?? new NodeBounds(100, 100, 400, 300));
        _windows[handle] = facts;
        return facts;
    }

    public void RemoveWindow(long handle) => _windows.TryRemove(handle, out _);

    public void Set32Bit(int processId) => _wow64[processId] = true;

    public JavaWindowFacts? Describe(long window) => _windows.TryGetValue(window, out var facts) ? facts : null;

    public IReadOnlyList<long> TopLevelWindows() => _windows.Values.Where(w => w.IsTopLevel).OrderBy(w => w.Handle).Select(w => w.Handle).ToArray();

    public long WindowAt(int x, int y) =>
        _windows.Values.Where(w => w.Rect is { } r && x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
            .OrderBy(w => w.Handle).Select(w => w.Handle).FirstOrDefault();

    public long RootOf(long window) => _windows.ContainsKey(window) ? window : 0;

    public bool? Is32Bit(int processId) => _wow64.TryGetValue(processId, out var value) ? value : false;

    public string? ProcessName(int processId) => _windows.Values.Any(w => w.ProcessId == processId) ? "java.exe" : null;
}
