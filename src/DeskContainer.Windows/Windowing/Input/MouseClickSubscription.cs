using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

// Runs low-level mouse/escape hooks on a dedicated pump thread so UI stalls cannot freeze the cursor.
public sealed unsafe partial class MouseClickSubscription : IDisposable
{
    private const int LowLevelMouseHook = 14;
    private const int LowLevelKeyboardHook = 13;
    private const uint PointerWatchMessage = 0x8001;
    private const uint PointerAckMessage = 0x8002;
    private const uint EscapeWatchMessage = 0x8003;
    private const uint DragEscapeWatchMessage = 0x8004;

    [ThreadStatic] private static nint _receiver;
    [ThreadStatic] private static uint _message;
    [ThreadStatic] private static uint _foregroundMessage;
    [ThreadStatic] private static uint _escapeMessage;
    [ThreadStatic] private static nint _dragWindow;
    [ThreadStatic] private static uint _dragEscapeMessage;
    [ThreadStatic] private static nint _pointerWindow;
    [ThreadStatic] private static uint _pointerLeaveMessage;
    [ThreadStatic] private static bool _pointerLeavePending;
    [ThreadStatic] private static MouseButtonState? _hookButtons;
    private static long _pressPoint;

    [ThreadStatic] private static MouseClickSubscription? _current;
    private volatile PointerZone? _zone;

    // Only crossings reach the UI thread, even with a high polling rate mouse.
    private sealed class PointerZone(nint window, uint message, Win32.Rect bounds, bool inside)
    {
        private bool _inside = inside;

        public void Update(Win32.Point p)
        {
            bool hit = p.X >= bounds.Left && p.X < bounds.Right && p.Y >= bounds.Top && p.Y < bounds.Bottom;
            if (hit == _inside) return;
            _inside = hit;
            Win32.PostMessage(window, message, hit ? 1u : 0u, 0);
        }
    }

    public void WatchZone(nint window, uint message, Win32.Rect bounds, bool inside) =>
        _zone = window == 0 ? null : new(window, message, bounds, inside);

    private readonly MouseButtonState _buttons = new();
    private readonly Thread _thread;
    private uint _threadId;
    private int _disposed;

    public MouseClickSubscription(nint receiver, uint message)
        : this(receiver, message, 0) { }

    public MouseClickSubscription(nint receiver, uint message, uint foregroundMessage)
    {
        using var ready = new ManualResetEventSlim(false);
        Exception? startupError = null;
        _thread = new Thread(() => Run(receiver, message, foregroundMessage, ready, error => startupError = error))
        {
            Name = "Desktop Input Hook",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        ready.Wait();
        if (startupError is not null)
        {
            _thread.Join();
            throw startupError;
        }
    }

    private void Run(nint receiver, uint message, uint foregroundMessage, ManualResetEventSlim ready, Action<Exception> fail)
    {
        using var hook = new HookHandle();
        HookHandle? escapeHook = null;
        nint foregroundHook = 0;
        try
        {
            Win32.PeekMessage(out _, 0, 0, 0, 0);
            _threadId = Win32.GetCurrentThreadId();
            nint handle = SetWindowsHookEx(LowLevelMouseHook, &OnMouse, Win32.GetModuleHandle(null), 0);
            if (handle == 0)
            {
                fail(new Win32Exception(Marshal.GetLastPInvokeError()));
                ready.Set();
                return;
            }
            hook.Initialize(handle);
            _current = this;
            _hookButtons = _buttons;
            _buttons.Start();
            _receiver = receiver;
            _message = message;
            _foregroundMessage = foregroundMessage;
            if (foregroundMessage != 0)
                foregroundHook = SetWinEventHook(3, 3, 0, &OnForeground, 0, 0, 0);
            ready.Set();

            while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                switch (msg.Id)
                {
                    case PointerWatchMessage:
                        uint leaveMessage = unchecked((uint)msg.WParam);
                        if (_pointerWindow != msg.LParam || _pointerLeaveMessage != leaveMessage)
                            (_pointerWindow, _pointerLeaveMessage, _pointerLeavePending) = (msg.LParam, leaveMessage, false);
                        break;
                    case PointerAckMessage:
                        if (_pointerWindow == msg.LParam) _pointerLeavePending = false;
                        break;
                    case EscapeWatchMessage:
                    case DragEscapeWatchMessage:
                        // Temporary groups and an active file drag can need Escape at the same time.
                        if (msg.Id == EscapeWatchMessage) _escapeMessage = (uint)msg.WParam;
                        else (_dragWindow, _dragEscapeMessage) = (msg.LParam, (uint)msg.WParam);
                        if (_escapeMessage == 0 && _dragWindow == 0)
                        {
                            escapeHook?.Dispose();
                            escapeHook = null;
                            break;
                        }
                        if (escapeHook != null) break;
                        nint keyHook = SetWindowsHookEx(LowLevelKeyboardHook, &OnEscape, Win32.GetModuleHandle(null), 0);
                        if (keyHook != 0)
                        {
                            escapeHook = new HookHandle();
                            escapeHook.Initialize(keyHook);
                        }
                        break;
                    default:
                        Win32.TranslateMessage(in msg);
                        Win32.DispatchMessage(in msg);
                        break;
                }
            }
        }
        finally
        {
            escapeHook?.Dispose();
            if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
            _pointerWindow = 0;
            _pointerLeaveMessage = 0;
            _pointerLeavePending = false;
            _escapeMessage = 0;
            _dragWindow = 0;
            _dragEscapeMessage = 0;
            _foregroundMessage = 0;
            _buttons.Stop();
            _current = null;
            _hookButtons = null;
            _message = 0;
            _receiver = 0;
        }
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
        if (code == 0)
        {
            // Recorded on the hook thread, so the state is current even when the UI thread is busy.
            _hookButtons?.Record((uint)kind);
            if (kind == 0x0200) _current?._zone?.Update(*(Win32.Point*)data);
        }
        if (code == 0 && _receiver != 0)
        {
            if (kind is 0x0201 or 0x0204 or 0x0207 or 0x020B)
            {
                // The first member of MSLLHOOKSTRUCT is the screen POINT.
                var pointer = *(Win32.Point*)data;
                nint clickedWindow = Win32.WindowFromPoint(pointer);
                // A press can be swallowed by another window that holds the mouse capture. Keep the
                // button kind and the press point so the receiver can still start a gesture.
                if (kind == 0x0201) Volatile.Write(ref _pressPoint, ((long)pointer.Y << 32) | (uint)pointer.X);
                Win32.PostMessage(_receiver, _message, kind, clickedWindow);
            }
            else if (kind == 0x0200 && _pointerWindow != 0 && !_pointerLeavePending &&
                Win32.GetAncestor(Win32.WindowFromPoint(*(Win32.Point*)data), 2) != _pointerWindow)
            {
                _pointerLeavePending = Win32.PostMessage(_receiver, _pointerLeaveMessage, 0, _pointerWindow) != 0;
            }
        }

        return CallNextHookEx(0, code, kind, data);
    }

    /// <summary>Screen point of the latest left button press seen by the hook.</summary>
    public Win32.Point PressPoint
    {
        get
        {
            long packed = Volatile.Read(ref _pressPoint);
            return new(unchecked((int)(uint)packed), unchecked((int)(packed >> 32)));
        }
    }

    /// <summary>
    /// Whether a mouse button is still held. The hook record covers the UIPI case where this process does
    /// not own the foreground window and GetAsyncKeyState silently reports nothing; while the process does
    /// own it the system state stays authoritative, so a stale record can never keep a finished drag alive.
    /// </summary>
    public bool IsButtonHeld(int virtualKey) =>
        Win32.GetAsyncKeyState(virtualKey) < 0 || (!OwnsForeground && _buttons.IsHeld(virtualKey));

    private static bool OwnsForeground
    {
        get
        {
            nint foreground = Win32.GetForegroundWindow();
            return foreground != 0 &&
                NativeMethods.GetWindowThreadProcessId(foreground, out uint processId) != 0 &&
                processId == (uint)Environment.ProcessId;
        }
    }

    public void WatchPointerLeave(nint window, uint message)
    {
        if (Volatile.Read(ref _disposed) == 0 && _threadId != 0)
            Win32.PostThreadMessage(_threadId, PointerWatchMessage, message, window);
    }

    public void AcknowledgePointerLeave(nint window)
    {
        if (Volatile.Read(ref _disposed) == 0 && _threadId != 0)
            Win32.PostThreadMessage(_threadId, PointerAckMessage, 0, window);
    }

    public void WatchEscape(uint message)
    {
        if (Volatile.Read(ref _disposed) == 0 && _threadId != 0)
            Win32.PostThreadMessage(_threadId, EscapeWatchMessage, message, 0);
    }

    public void WatchDragEscape(nint window, uint message)
    {
        if (Volatile.Read(ref _disposed) == 0 && _threadId != 0)
            Win32.PostThreadMessage(_threadId, DragEscapeWatchMessage, message, window);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnEscape(int code, nuint kind, nint data)
    {
        if (code == 0 && kind is 0x0100 or 0x0104 && *(uint*)data == 0x1B)
        {
            if (_dragWindow != 0) Win32.PostMessage(_dragWindow, _dragEscapeMessage, 0, 0);
            if (_escapeMessage != 0) Win32.PostMessage(_receiver, _escapeMessage, 0, 0);
        }
        return CallNextHookEx(0, code, kind, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_threadId != 0) Win32.PostThreadMessage(_threadId, 0x0012, 0, 0);
        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId) _thread.Join(2000);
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
