using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Shell creates a drag image at the source, well before OLE calls any destination.
public sealed unsafe partial class ShellDragWatch : IDisposable
{
    [ThreadStatic] private static ShellDragWatch? _active;
    private readonly nint _window, _hook;
    private readonly uint _message;

    public ShellDragWatch(nint window, uint message)
    {
        _window = window;
        _message = message;
        const uint show = 0x8002;
        _hook = SetWinEventHook(show, show, 0, &OnShow, 0, 0, 0);
        if (_hook == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        _active = this;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnShow(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (objectId == 0 && _active is { } watch && watch._hook == hook && Win32.HasClass(window, "SysDragImage"))
            Win32.PostMessage(watch._window, watch._message, 0, window);
    }

    public void Dispose()
    {
        if (_active != this) return;
        _active = null;
        UnhookWinEvent(_hook);
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWinEventHook(uint minimum, uint maximum, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback,
        uint processId, uint threadId, uint flags);
    [LibraryImport("user32.dll")] private static partial int UnhookWinEvent(nint hook);
}
