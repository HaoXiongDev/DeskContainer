using System.Collections.Concurrent;
using DeskContainer.Windows;

namespace DeskContainer.App;

// This STA owns the desktop session and runs file metadata and launch operations.
internal sealed class ShellDispatcher : IDisposable
{
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly Thread _thread;
    private readonly TaskCompletionSource<uint> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DesktopShellSession? _session;
    private bool _disposed;

    public ShellDispatcher()
    {
        _thread = new Thread(Run) { Name = "Desktop Shell STA", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> Invoke<T>(Func<DesktopShellSession, T> operation) => Invoke(() =>
    {
        try
        {
            _session ??= DesktopShellSession.Open();
            return operation(_session);
        }
        catch (DesktopShellException)
        {
            _session?.Dispose();
            _session = null;
            throw;
        }
    });

    public async Task<T> Invoke<T>(Func<T> operation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint threadId = await _ready.Task.ConfigureAwait(false);
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(() =>
        {
            try { result.SetResult(operation()); }
            catch (Exception exception) { result.SetException(exception); }
        });
        if (Win32.PostThreadMessage(threadId, 0x8001, 0, 0) == 0)
            throw new InvalidOperationException("无法调度桌面操作。");
        return await result.Task.ConfigureAwait(false);
    }

    private void Run()
    {
        try
        {
            using var apartment = new OleApartment();
            Win32.PeekMessage(out _, 0, 0, 0, 0);
            _ready.SetResult(Win32.GetCurrentThreadId());
            try
            {
                while (Win32.GetMessage(out var message, 0, 0, 0) > 0)
                {
                    if (message.Id == 0x8001)
                    {
                        while (_queue.TryDequeue(out var operation)) operation();
                    }
                    else { Win32.TranslateMessage(in message); Win32.DispatchMessage(in message); }
                }
            }
            finally { _session?.Dispose(); }
        }
        catch (Exception exception)
        {
            if (!_ready.TrySetException(exception))
                AppLog.Write("ERROR", "桌面 Shell 线程已停止。", exception);
        }
    }

    public Task Reset() => Invoke(() => { _session?.Dispose(); _session = null; return true; });

    public void Dispose()
    {
        _disposed = true;
        try { Win32.PostThreadMessage(_ready.Task.GetAwaiter().GetResult(), 0x12, 0, 0); }
        catch when (_ready.Task.IsFaulted) { }
        _thread.Join();
    }
}
