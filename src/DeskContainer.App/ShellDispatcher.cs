using System.Collections.Concurrent;
using DeskContainer.Windows;

namespace DeskContainer.App;

// This STA owns all Shell objects and pumps messages between commands. Settling a move
// blocks this worker while the UI STA continues to respond to input and paint requests.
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

    public async Task<T> Invoke<T>(Func<DesktopShellSession, T> operation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint threadId = await _ready.Task.ConfigureAwait(false);
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(() =>
        {
            try
            {
                _session ??= DesktopShellSession.Open();
                result.SetResult(operation(_session));
            }
            catch (Exception exception)
            {
                _session?.Dispose();
                _session = null;
                result.SetException(exception);
            }
        });
        if (Win32.PostThreadMessage(threadId, 0x8001, 0, 0) == 0)
            throw new InvalidOperationException("无法调度桌面操作。");
        return await result.Task.ConfigureAwait(false);
    }

    private void Run()
    {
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

    public Task Reset() => Invoke(session => { session.Dispose(); _session = null; return true; });

    public void Dispose()
    {
        _disposed = true;
        Win32.PostThreadMessage(_ready.Task.GetAwaiter().GetResult(), 0x12, 0, 0);
        _thread.Join();
    }
}
