using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

// Install and dispose on the window's message-loop thread.
public sealed unsafe partial class MouseClickSubscription : IDisposable
{
    private const int LowLevelMouseHook = 14;
    private const int LowLevelKeyboardHook = 13;

    [ThreadStatic] private static nint _receiver;
    [ThreadStatic] private static uint _message;
    [ThreadStatic] private static uint _foregroundMessage;
    [ThreadStatic] private static uint _escapeMessage;
    [ThreadStatic] private static nint _pointerWindow;
    [ThreadStatic] private static uint _pointerLeaveMessage;
    [ThreadStatic] private static bool _pointerLeavePending;

    private readonly HookHandle _hook = new();
    private readonly nint _foregroundHook;
    private HookHandle? _escapeHook;

    public MouseClickSubscription(nint receiver, uint message)
        : this(receiver, message, 0) { }

    public MouseClickSubscription(nint receiver, uint message, uint foregroundMessage)
    {
        if (_receiver != 0) throw new InvalidOperationException("当前线程已注册鼠标点击通知。");

        nint handle = SetWindowsHookEx(LowLevelMouseHook, &OnMouse, Win32.GetModuleHandle(null), 0);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        _hook.Initialize(handle);
        _receiver = receiver;
        _message = message;
        _foregroundMessage = foregroundMessage;
        if (foregroundMessage != 0)
            _foregroundHook = SetWinEventHook(3, 3, 0, &OnForeground, 0, 0, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnForeground(nint hook, uint kind, nint window, int objectId, int childId,
        uint threadId, uint timestamp)
    {
        if (_receiver != 0 && _foregroundMessage != 0)
            Win32.PostMessage(_receiver, _foregroundMessage, 0, window);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnMouse(int code, nuint kind, nint data)
    {
        if (code == 0 && _receiver != 0)
        {
            // The first member of MSLLHOOKSTRUCT is the screen POINT.
            if (kind is 0x0201 or 0x0204 or 0x0207 or 0x020B)
            {
                nint clickedWindow = Win32.WindowFromPoint(*(Win32.Point*)data);
                Win32.PostMessage(_receiver, _message, 0, clickedWindow);
            }
            else if (kind == 0x0200 && _pointerWindow != 0 && !_pointerLeavePending &&
                Win32.GetAncestor(Win32.WindowFromPoint(*(Win32.Point*)data), 2) != _pointerWindow)
            {
                _pointerLeavePending = Win32.PostMessage(_receiver, _pointerLeaveMessage, 0, _pointerWindow) != 0;
            }
        }

        return CallNextHookEx(0, code, kind, data);
    }

    public void WatchPointerLeave(nint window, uint message)
    {
        if (_pointerWindow == window && _pointerLeaveMessage == message) return;
        (_pointerWindow, _pointerLeaveMessage, _pointerLeavePending) = (window, message, false);
    }

    public void AcknowledgePointerLeave(nint window)
    {
        if (_pointerWindow == window) _pointerLeavePending = false;
    }

    public void WatchEscape(uint message)
    {
        if (message == _escapeMessage) return;
        _escapeHook?.Dispose();
        _escapeHook = null;
        _escapeMessage = 0;
        if (message == 0) return;

        nint handle = SetWindowsHookEx(LowLevelKeyboardHook, &OnEscape, Win32.GetModuleHandle(null), 0);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        _escapeHook = new HookHandle();
        _escapeHook.Initialize(handle);
        _escapeMessage = message;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnEscape(int code, nuint kind, nint data)
    {
        if (code == 0 && kind is 0x0100 or 0x0104 && _escapeMessage != 0 && *(uint*)data == 0x1B)
            Win32.PostMessage(_receiver, _escapeMessage, 0, 0);
        return CallNextHookEx(0, code, kind, data);
    }

    public void Dispose()
    {
        if (_hook.IsClosed) return;
        WatchEscape(0);
        WatchPointerLeave(0, 0);
        _receiver = 0;
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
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

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint minimum, uint maximum, nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback,
        uint processId, uint threadId, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWinEvent(nint hook);
}
