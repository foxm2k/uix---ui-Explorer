using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Uix.Platform.Windows.Input;

/// <summary>
/// Real <c>SendInput</c> (CsWin32). One call per batch, so a click's move, down and up arrive without other input in between
/// (SPEC-PHASE4 §5.9). Must run on the <see cref="InputThread"/> (CLAUDE.md invariant 3: hardware input only on <c>Uix.Input</c>).
/// </summary>
public sealed class InputInjector : IInputInjector
{
    /// <summary><c>sizeof(INPUT)</c>: 40 bytes on x64 (probe P3).</summary>
    public static int InputSize => Marshal.SizeOf<INPUT>();

    public int Inject(IReadOnlyList<NativeInput> batch) => Inject(batch, extraInfo: 0);

    /// <summary>
    /// Tests only (S27, AK-R1 with real hooks): input carrying <paramref name="extraInfo"/> in <c>dwExtraInfo</c>, e.g.
    /// <see cref="RecorderInputHooks.TestMarker"/>. The daemon never sends a marker.
    /// </summary>
    internal int Inject(IReadOnlyList<NativeInput> batch, nuint extraInfo)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return 0;
        }

        var inputs = new INPUT[batch.Count];
        for (var i = 0; i < batch.Count; i++)
        {
            inputs[i] = ToNative(batch[i], extraInfo);
        }

        return (int)PInvoke.SendInput(inputs, InputSize);
    }

    internal static INPUT ToNative(NativeInput input, nuint extraInfo = 0)
    {
        var native = new INPUT();
        if (input.Type == NativeInputType.Mouse)
        {
            native.type = INPUT_TYPE.INPUT_MOUSE;
            native.Anonymous.mi.dx = input.Dx;
            native.Anonymous.mi.dy = input.Dy;
            native.Anonymous.mi.dwFlags = (MOUSE_EVENT_FLAGS)(uint)input.MouseFlags;
            native.Anonymous.mi.dwExtraInfo = extraInfo;
        }
        else
        {
            native.type = INPUT_TYPE.INPUT_KEYBOARD;
            native.Anonymous.ki.wVk = (VIRTUAL_KEY)input.VirtualKey;
            native.Anonymous.ki.wScan = input.IsUnicode
                ? input.Scan
                : (ushort)PInvoke.MapVirtualKey(input.VirtualKey, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
            native.Anonymous.ki.dwFlags = (KEYBD_EVENT_FLAGS)(uint)input.KeyFlags;
            native.Anonymous.ki.dwExtraInfo = extraInfo;
        }

        return native;
    }
}

/// <summary>
/// The thread <c>Uix.Input</c>: every <c>SendInput</c> of the daemon runs here, one work item at a time (one mouse, one keyboard;
/// SPEC-PHASE4 §5.9). Per-monitor-v2 DPI aware, so cursor positions are physical pixels.
/// </summary>
public sealed class InputThread : IDisposable
{
    public const string Name = "Uix.Input";

    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;

    public InputThread()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = Name };
        _thread.Start();
    }

    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public Task<T> InvokeAsync<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try
                {
                    done.TrySetResult(work());
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            done.TrySetException(new ObjectDisposedException(nameof(InputThread)));
        }

        return done.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (!IsCurrentThread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private void Run()
    {
        using var dpi = PerMonitorScope.Enter();
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            work();
        }
    }
}
