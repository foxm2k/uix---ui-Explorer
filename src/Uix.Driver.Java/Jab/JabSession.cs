namespace Uix.Driver.Java.Jab;

/// <summary>
/// The native calls of one job (or of a maintenance pass) on the call thread. Every Java object it returns is a <b>transient</b>
/// reference of the session: it is released when the session ends (also after an exception or an abandoned job) unless the object
/// table took it over (<see cref="Adopt"/>). Calls of an abandoned job stop with <see cref="JabAbandonedException"/> right after the
/// native call returned (a returned reference is recorded first, so it is released too).
/// </summary>
internal sealed class JabSession : IDisposable
{
    private readonly JabBridge _bridge;
    private readonly IJabApi _api;
    private readonly JavaDiagnostics _diagnostics;
    private readonly JabJob? _job;
    private readonly HashSet<(int Vm, long Reference)> _transient = [];

    public JabSession(JabBridge bridge, IJabApi api, JavaDiagnostics diagnostics, JabJob? job)
    {
        _bridge = bridge;
        _api = api;
        _diagnostics = diagnostics;
        _job = job;
    }

    private string Target => _job?.Target ?? "a release";

    /// <summary>Transient references held right now (tests).</summary>
    public int TransientCount => _transient.Count;

    public bool IsJavaWindow(long window) => Checked(_bridge.Native(Target, () => _api.IsJavaWindow(window)));

    /// <summary>The root context of a top-level window (transient), or <c>null</c>.</summary>
    public (int VmId, long Context)? ContextFromHwnd(long window)
    {
        var (ok, vm, context) = _bridge.Native(Target, () => _api.GetContextFromHwnd(window, out var v, out var c) ? (true, v, c) : (false, v, c));
        if (ok)
        {
            Own(vm, context);
        }

        Check();
        return ok ? (vm, context) : null;
    }

    public long HwndOf(int vm, long context) => Checked(_bridge.Native(Target, () => _api.GetHwndFromContext(vm, context)));

    /// <summary>The context at a point (Java coordinates) below <paramref name="parent"/> (transient), or 0.</summary>
    public long At(int vm, long parent, int x, int y)
    {
        var context = _bridge.Native(Target, () => _api.GetContextAt(vm, parent, x, y, out var c) ? c : 0);
        Own(vm, context);
        Check();
        return context;
    }

    public JabContextInfo? Info(int vm, long context) =>
        Checked(_bridge.Native(Target, () => _api.GetContextInfo(vm, context, out var info) ? info : null));

    /// <summary>Child <paramref name="index"/> (transient), 0 if none.</summary>
    public long Child(int vm, long context, int index)
    {
        var child = _bridge.Native(Target, () => _api.GetChild(vm, context, index));
        Own(vm, child);
        Check();
        return child;
    }

    /// <summary>The parent (transient), 0 for a top-level context.</summary>
    public long Parent(int vm, long context)
    {
        var parent = _bridge.Native(Target, () => _api.GetParent(vm, context));
        Own(vm, parent);
        Check();
        return parent;
    }

    public bool IsSame(int vm, long first, long second) => Checked(_bridge.Native(Target, () => _api.IsSameObject(vm, first, second)));

    public string? VirtualName(int vm, long context) => Checked(_bridge.Native(Target, () => _api.GetVirtualName(vm, context)));

    public JabVersionInfo? Version(int vm) => Checked(_bridge.Native(Target, () => _api.GetVersionInfo(vm, out var info) ? info : null));

    // ---- Action support (S21b) ----

    public IReadOnlyList<string> Actions(int vm, long context) => Checked(_bridge.Native(Target, () => _api.GetActions(vm, context)));

    public bool IsChildSelected(int vm, long context, int index) => Checked(_bridge.Native(Target, () => _api.IsChildSelected(vm, context, index)));

    /// <summary>The element's text, <c>null</c> if unreadable. Never for password text (the caller checks the role).</summary>
    public string? Text(int vm, long context, int maxLength) => Checked(_bridge.Native(Target, () => _api.GetText(vm, context, maxLength)));

    /// <summary>The mutating calls below are made only by the action executor's work (<c>JavaActionWork</c>, contract test).</summary>
    public bool DoAction(int vm, long context, string action) => Checked(_bridge.Native(Target, () => _api.DoAction(vm, context, action)));

    public bool SetTextContents(int vm, long context, string text) => Checked(_bridge.Native(Target, () => _api.SetTextContents(vm, context, text)));

    public bool RequestFocus(int vm, long context) => Checked(_bridge.Native(Target, () => _api.RequestFocus(vm, context)));

    public void AddSelection(int vm, long context, int index) => Checked(_bridge.Native(Target, () =>
    {
        _api.AddSelection(vm, context, index);
        return 0;
    }));

    /// <summary>
    /// Clears the selection and selects <paramref name="index"/> in one native step (review S21b): an abandoned job between the two
    /// calls would otherwise leave the user's selection empty.
    /// </summary>
    public void ReplaceSelection(int vm, long context, int index) => Checked(_bridge.Native(Target, () =>
    {
        _api.ClearSelection(vm, context);
        _api.AddSelection(vm, context, index);
        return 0;
    }));

    /// <summary>Releases a transient reference now (e.g. a visited subtree), instead of at the end of the session.</summary>
    public void Release(int vm, long reference)
    {
        if (reference != 0 && _transient.Remove((vm, reference)))
        {
            NativeRelease(vm, reference);
            _diagnostics.TransientReleased();
        }
    }

    /// <summary>The object table takes the reference over (it is no longer released with the session).</summary>
    public void Adopt(int vm, long reference)
    {
        if (!_transient.Remove((vm, reference)))
        {
            throw new InvalidOperationException("Only a transient reference of this session can be adopted.");
        }

        _diagnostics.Adopted();
    }

    /// <summary>Releases a reference the object table owned (maintenance, on this thread).</summary>
    public void ReleaseOwned(int vm, long reference)
    {
        NativeRelease(vm, reference);
        _diagnostics.OwnedReleased();
    }

    public void Dispose()
    {
        foreach (var (vm, reference) in _transient)
        {
            try
            {
                NativeRelease(vm, reference);
            }
            catch (Exception)
            {
                // best effort: never mask the job's own result
            }

            _diagnostics.TransientReleased();
        }

        _transient.Clear();
    }

    private void NativeRelease(int vm, long reference) => _bridge.Native(Target, () =>
    {
        _api.Release(vm, reference);
        return 0;
    });

    private void Own(int vm, long reference)
    {
        if (reference != 0 && _transient.Add((vm, reference)))
        {
            _diagnostics.TransientAcquired();
        }
    }

    private T Checked<T>(T value)
    {
        Check();
        return value;
    }

    private void Check()
    {
        if (_job is { IsAbandoned: true })
        {
            throw new JabAbandonedException();
        }
    }
}
