using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed unsafe partial class TaskbarEvents : IDisposable
{
    [ThreadStatic] private static Action? _signal;
    private readonly nint _hook;

    public TaskbarEvents(uint explorer, Action signal)
    {
        _signal = signal;
        _hook = SetWinEventHook(0x8000, 0x8002, 0, &Changed, explorer, 0, 0);
        if (_hook == 0) throw new InvalidOperationException("无法监听系统任务栏。");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Changed(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (obj == 0 && child == 0 && hwnd != 0 && TaskbarShell.IsTaskbar(hwnd)) _signal?.Invoke();
    }

    public void Dispose()
    {
        _signal = null;
        UnhookWinEvent(_hook);
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint min, uint max, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback,
        uint pid, uint thread, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWinEvent(nint hook);
}
