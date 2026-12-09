using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

// Install and dispose on the window's message-loop thread.
public sealed unsafe partial class MouseClickSubscription : IDisposable
{
    private const int LowLevelMouseHook = 14;

    [ThreadStatic] private static nint _receiver;
    [ThreadStatic] private static uint _message;

    private readonly HookHandle _hook = new();

    public MouseClickSubscription(nint receiver, uint message)
    {
        if (_receiver != 0) throw new InvalidOperationException("当前线程已注册鼠标点击通知。");

        nint handle = SetWindowsHookEx(LowLevelMouseHook, &OnMouse, Win32.GetModuleHandle(null), 0);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        _hook.Initialize(handle);
        _receiver = receiver;
        _message = message;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnMouse(int code, nuint kind, nint data)
    {
        if (code == 0 && _receiver != 0 && kind is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            // The first member of MSLLHOOKSTRUCT is the click's screen POINT.
            nint clickedWindow = Win32.WindowFromPoint(*(Win32.Point*)data);
            Win32.PostMessage(_receiver, _message, 0, clickedWindow);
        }

        return CallNextHookEx(0, code, kind, data);
    }

    public void Dispose()
    {
        if (_hook.IsClosed) return;
        _receiver = 0;
        _hook.Dispose();
    }

    private sealed class HookHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public HookHandle() : base(ownsHandle: true) { }
        public void Initialize(nint value) => SetHandle(value);
        protected override bool ReleaseHandle() => UnhookWindowsHookEx(handle) != 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(int id, delegate* unmanaged[Stdcall]<int, nuint, nint, nint> callback, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint wParam, nint lParam);
}
