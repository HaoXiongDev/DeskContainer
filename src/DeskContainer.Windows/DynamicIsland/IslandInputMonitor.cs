using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows.DynamicIsland;

public sealed unsafe partial class IslandInputMonitor : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;

    [ThreadStatic] private static nint _receiver;
    [ThreadStatic] private static uint _altMessage;
    [ThreadStatic] private static bool _altDown;

    private readonly Thread _thread;
    private uint _threadId;
    private int _disposed;

    public IslandInputMonitor(nint receiver, uint altMessage)
    {
        using var ready = new ManualResetEventSlim(false);
        Exception? startupError = null;
        _thread = new Thread(() => Run(receiver, altMessage, ready, error => startupError = error))
        {
            Name = "Dynamic Island Alt Monitor",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        ready.Wait();
        if (startupError is not null)
        {
            _thread.Join(1500);
            throw startupError;
        }
    }

    private void Run(nint receiver, uint altMessage, ManualResetEventSlim ready, Action<Exception> fail)
    {
        using var keyHook = new HookHandle();
        try
        {
            Win32.PeekMessage(out _, 0, 0, 0, 0);
            _threadId = Win32.GetCurrentThreadId();
            _receiver = receiver;
            _altMessage = altMessage;
            _altDown = false;

            nint k = SetWindowsHookEx(WhKeyboardLl, &OnKeyboard, Win32.GetModuleHandle(null), 0);
            if (k == 0)
            {
                fail(new Win32Exception(Marshal.GetLastPInvokeError()));
                ready.Set();
                return;
            }

            keyHook.Initialize(k);
            ready.Set();
            while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(in msg);
                Win32.DispatchMessage(in msg);
            }
        }
        finally
        {
            _altDown = false;
            _receiver = 0;
            _altMessage = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnKeyboard(int code, nuint wParam, nint lParam)
    {
        if (code == 0 && _receiver != 0 && _altMessage != 0)
        {
            uint vk = *(uint*)lParam;
            if (vk is 0x12 or 0xA4 or 0xA5)
            {
                bool down = (uint)wParam is WmKeyDown or WmSysKeyDown;
                bool up = (uint)wParam is WmKeyUp or WmSysKeyUp;
                if (down && !_altDown)
                {
                    _altDown = true;
                    Win32.PostMessage(_receiver, _altMessage, 1, 0);
                }
                else if (up && _altDown)
                {
                    _altDown = false;
                    Win32.PostMessage(_receiver, _altMessage, 0, 0);
                }
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_threadId != 0)
        {
            Win32.PostThreadMessage(_threadId, 0x0012, 0, 0);
        }

        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
        {
            _thread.Join(1500);
        }
    }

    private sealed class HookHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public HookHandle() : base(ownsHandle: true) { }
        public void Initialize(nint value) => SetHandle(value);
        protected override bool ReleaseHandle() => UnhookWindowsHookEx(handle) != 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(
        int id,
        delegate* unmanaged[Stdcall]<int, nuint, nint, nint> callback,
        nint module,
        uint threadId);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint wParam, nint lParam);
}
