using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Uix.Platform.Windows;

/// <summary>
/// Dedicated thread with a Win32 message loop. Owns overlay windows and low-level hooks.
/// Never perform UI Automation calls on this thread (ARCHITECTURE §6).
/// </summary>
public sealed class Win32UiThread : IDisposable
{
    private const uint WmInvoke = PInvoke.WM_APP + 1;

    private readonly Thread _thread;
    private readonly ConcurrentQueue<WorkItem> _queue = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint _nativeThreadId;
    private volatile bool _loopExited;
    private int _disposed;

    private Win32UiThread(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>Raised (on the UI thread) when a posted action throws.</summary>
    public event Action<Exception>? UnhandledException;

    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public static async Task<Win32UiThread> StartAsync(string name = "Uix.Win32Ui")
    {
        var ui = new Win32UiThread(name);
        ui._thread.Start();
        await ui._ready.Task.ConfigureAwait(false);
        return ui;
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return InvokeAsync(() =>
        {
            action();
            return true;
        });
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (IsCurrentThread)
        {
            Execute(func, tcs);
            return tcs.Task;
        }

        Enqueue(new WorkItem(() => Execute(func, tcs), ex => tcs.TrySetException(ex)));
        return tcs.Task;
    }

    /// <summary>Fire-and-forget; exceptions are reported via <see cref="UnhandledException"/>.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Enqueue(new WorkItem(action, static _ => { }));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_loopExited)
        {
            try
            {
                Enqueue(new WorkItem(static () => PInvoke.PostQuitMessage(0), static _ => { }));
            }
            catch (ObjectDisposedException)
            {
                // Loop already gone.
            }
        }

        if (!IsCurrentThread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private static void Execute<T>(Func<T> func, TaskCompletionSource<T> tcs)
    {
        try
        {
            tcs.TrySetResult(func());
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    private void Enqueue(WorkItem item)
    {
        if (_loopExited)
        {
            throw new ObjectDisposedException(nameof(Win32UiThread));
        }

        _queue.Enqueue(item);
        if (!PInvoke.PostThreadMessage(_nativeThreadId, WmInvoke, default, default) || _loopExited)
        {
            // The loop is gone (or going): make sure nothing waits forever.
            FailPending();
        }
    }

    private void Run()
    {
        _nativeThreadId = PInvoke.GetCurrentThreadId();

        // Force creation of the thread's message queue before anyone posts to it.
        PInvoke.PeekMessage(out _, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
        _ready.TrySetResult();

        try
        {
            while (true)
            {
                var result = PInvoke.GetMessage(out var msg, HWND.Null, 0, 0);
                if (result.Value is 0 or -1)
                {
                    break;
                }

                if (msg.hwnd.IsNull && msg.message == WmInvoke)
                {
                    Drain();
                    continue;
                }

                PInvoke.TranslateMessage(in msg);
                PInvoke.DispatchMessage(in msg);
            }
        }
        finally
        {
            _loopExited = true;
            FailPending();
            _exited.TrySetResult();
        }
    }

    private void Drain()
    {
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                item.Run();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Win32UiThread: posted action failed: {ex}");
                UnhandledException?.Invoke(ex);
            }
        }
    }

    private void FailPending()
    {
        while (_queue.TryDequeue(out var item))
        {
            item.Fail(new ObjectDisposedException(nameof(Win32UiThread)));
        }
    }

    private sealed record WorkItem(Action Run, Action<Exception> Fail);
}
