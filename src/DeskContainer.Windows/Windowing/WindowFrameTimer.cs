using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

// A single frame message may be pending even if rendering spans several timer ticks.
public sealed partial class WindowFrameTimer : IDisposable
{
    private readonly WaitHandle _timer;
    private readonly RegisteredWaitHandle _wait;
    private int _running, _pending;

    public WindowFrameTimer(nint window, uint message)
    {
        const uint highResolution = 2, synchronizeAndModify = 0x00100002;
        var handle = CreateWaitableTimerEx(0, 0, highResolution, synchronizeAndModify);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastPInvokeError());
            handle.Dispose();
            throw error;
        }
        _timer = new FrameWaitHandle { SafeWaitHandle = handle };
        try
        {
            _wait = ThreadPool.UnsafeRegisterWaitForSingleObject(_timer, (_, _) =>
            {
                if (Volatile.Read(ref _running) != 0 && Interlocked.Exchange(ref _pending, 1) == 0 &&
                    Win32.PostMessage(window, message, 0, 0) == 0)
                    AcknowledgeFrame();
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch { _timer.Dispose(); throw; }
    }

    public void Start(int intervalMs)
    {
        long due = -intervalMs * 10_000L;
        Volatile.Write(ref _running, 1);
        if (SetWaitableTimer(_timer.SafeWaitHandle, in due, intervalMs, 0, 0, 0) != 0) return;
        Volatile.Write(ref _running, 0);
        throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public void AcknowledgeFrame() => Volatile.Write(ref _pending, 0);

    public void Stop()
    {
        Volatile.Write(ref _running, 0);
        CancelWaitableTimer(_timer.SafeWaitHandle);
    }

    public void Dispose()
    {
        Stop();
        using var unregistered = new ManualResetEvent(false);
        if (_wait.Unregister(unregistered)) unregistered.WaitOne();
        _timer.Dispose();
    }

    private sealed class FrameWaitHandle : WaitHandle;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static partial SafeWaitHandle CreateWaitableTimerEx(nint attributes, nint name, uint flags, uint access);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period, nint callback, nint data, int resume);
    [LibraryImport("kernel32.dll")]
    private static partial int CancelWaitableTimer(SafeWaitHandle timer);
}
