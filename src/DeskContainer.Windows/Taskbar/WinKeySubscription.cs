using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Lightweight non-blocking WH_KEYBOARD_LL observer that posts a message when the user
// taps the Windows key (VK_LWIN / VK_RWIN without another key pressed in between).
public sealed unsafe partial class WinKeySubscription : IDisposable
{
    private const int LowLevelKeyboardHook = 13;
    private const uint WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const uint VkLWin = 0x5B, VkRWin = 0x5C;
    private const uint WmQuit = 0x0012;

    private static nint _receiver;
    private static uint _message;
    private static uint _downKey;
    private static bool _comboPressed;

    private readonly Thread _thread;
    private volatile uint _threadId;

    public WinKeySubscription(nint receiver, uint message)
    {
        _receiver = receiver;
        _message = message;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "DeskContainer.WinKey" };
        _thread.Start();
        ready.Wait();
    }

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        Win32.PeekMessage(out _, 0, 0, 0, 0); // Ensure message queue exists before Dispose can post WM_QUIT.
        nint hook = SetWindowsHookEx(LowLevelKeyboardHook, &OnKey, Win32.GetModuleHandle(null), 0);
        ready.Set();
        if (hook == 0) return;
        try
        {
            while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(in msg);
                Win32.DispatchMessage(in msg);
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
            _downKey = 0;
            _comboPressed = false;
            _receiver = 0;
            _message = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnKey(int code, nuint wParam, nint lParam)
    {
        if (code >= 0 && lParam != 0)
        {
            uint message = unchecked((uint)wParam);
            uint vk = ((KeyboardHookData*)lParam)->VirtualKey;
            bool isWin = vk is VkLWin or VkRWin;
            if (message is WmKeyDown or WmSysKeyDown)
            {
                if (isWin)
                {
                    if (_downKey == 0)
                    {
                        _downKey = vk;
                        _comboPressed = false;
                    }
                }
                else if (_downKey != 0)
                {
                    _comboPressed = true;
                }
            }
            else if (message is WmKeyUp or WmSysKeyUp && isWin && vk == _downKey)
            {
                bool tap = !_comboPressed;
                _downKey = 0;
                _comboPressed = false;
                if (tap && _receiver != 0 && _message != 0)
                    Win32.PostMessage(_receiver, _message, vk, 0);
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    public void Dispose()
    {
        uint threadId = _threadId;
        if (threadId != 0) PostThreadMessage(threadId, WmQuit, 0, 0);
        if (_thread.IsAlive) _thread.Join(1000);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookData
    {
        public uint VirtualKey, ScanCode, Flags, Time;
        public nuint ExtraInfo;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    private static partial int PostThreadMessage(uint threadId, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial nint SetWindowsHookEx(int id, delegate* unmanaged[Stdcall]<int, nuint, nint, nint> callback, nint module, uint threadId);
    [LibraryImport("user32.dll")]
    private static partial int UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint wp, nint lp);
}
