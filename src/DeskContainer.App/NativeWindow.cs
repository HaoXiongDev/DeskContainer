using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class NativeWindow : IDisposable
{
    private static readonly Dictionary<nint, NativeWindow> Windows = [];
    private static bool _registered;
    private readonly Func<uint, nuint, nint, nint?> _procedure;
    public static nint ApplicationIcon { get; } = LoadApplicationIcon();
    public nint Handle { get; }

    public unsafe NativeWindow(string title, uint style, uint extendedStyle, Win32.Rect bounds,
        nint owner, Func<uint, nuint, nint, nint?> procedure)
    {
        _procedure = procedure;
        if (!_registered)
        {
            fixed (char* name = "DeskContainer.Window")
            {
                var cls = new Win32.WindowClass
                {
                    Size = (uint)sizeof(Win32.WindowClass), Style = 8, Procedure = &WindowProcedure, // CS_DBLCLKS
                    Instance = Win32.GetModuleHandle(null), ClassName = name,
                    Cursor = Win32.LoadCursor(0, 32512), Icon = ApplicationIcon, SmallIcon = ApplicationIcon,
                };
                if (Win32.RegisterClassEx(ref cls) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            _registered = true;
        }
        Handle = Win32.CreateWindowEx(extendedStyle, "DeskContainer.Window", title, style,
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, owner, 0, Win32.GetModuleHandle(null), 0);
        if (Handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        Windows.Add(Handle, this);
    }

    private static nint LoadApplicationIcon()
    {
        const int applicationIconResourceId = 32512;
        nint icon = Win32.LoadIcon(Win32.GetModuleHandle(null), applicationIconResourceId);
        return icon != 0 ? icon : Win32.LoadIcon(0, applicationIconResourceId);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(nint hwnd, uint message, nuint wp, nint lp)
    {
        try
        {
            if (Windows.TryGetValue(hwnd, out var window))
            {
                nint? result = window._procedure(message, wp, lp);
                if (result.HasValue) return result.Value;
            }
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", "窗口消息处理失败。", exception);
        }
        return Win32.DefWindowProc(hwnd, message, wp, lp);
    }

    public void Dispose()
    {
        Win32.DestroyWindow(Handle);
        Windows.Remove(Handle);
    }
}

internal sealed class WindowSynchronizationContext(nint window) : SynchronizationContext
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
    public override void Post(SendOrPostCallback callback, object? state)
    {
        _pending.Enqueue((callback, state));
        Win32.PostMessage(window, 0x8002, 0, 0);
    }
    public void Dispatch()
    {
        while (_pending.TryDequeue(out var work)) work.Callback(work.State);
    }
}
