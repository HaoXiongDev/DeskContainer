using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed class NativeWindow : IDisposable
{
    private static readonly Dictionary<nint, NativeWindow> Windows = [];
    private static bool _registered;
    private readonly Func<uint, nuint, nint, nint?> _procedure;
    private readonly Action<Exception> _reportFailure;
    public static nint ApplicationIcon { get; } = LoadApplicationIcon();
    public nint Handle { get; }

    public unsafe NativeWindow(string title, uint style, uint extendedStyle, Win32.Rect bounds,
        nint owner, Func<uint, nuint, nint, nint?> procedure, Action<Exception> reportFailure)
    {
        _procedure = procedure;
        _reportFailure = reportFailure;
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
        if (Windows.TryGetValue(hwnd, out var window))
        {
            try
            {
                nint? result = window._procedure(message, wp, lp);
                if (result.HasValue) return result.Value;
            }
            catch (Exception exception) { window._reportFailure(exception); }
        }
        return Win32.DefWindowProc(hwnd, message, wp, lp);
    }

    public bool PlaceAbove(nint below) => PlaceAbove(Handle, below);

    internal static bool PlaceAbove(nint window, nint below)
    {
        if (Win32.IsWindow(below) == 0) return false;
        const uint gwHwndPrev = 3;
        const uint swpNoSize = 0x0001, swpNoMove = 0x0002, swpNoZOrder = 0x0004;
        const uint swpNoActivate = 0x0010, swpShowWindow = 0x0040, swpNoOwnerZOrder = 0x0200;
        bool hidden = Win32.IsWindowVisible(window) == 0;
        uint flags = swpNoSize | swpNoMove | swpNoActivate | swpNoOwnerZOrder;
        if (hidden) flags |= swpShowWindow;
        nint previous = Win32.GetWindow(below, gwHwndPrev);
        if (previous == 0)
            return Win32.IsWindow(below) != 0 && Position(0, flags);

        // Some Shell windows reject use as a Z-order anchor. Walk upward to an allowed slot.
        for (int attempt = 0; previous != 0 && attempt < 256; attempt++)
        {
            if (previous == window)
                return !hidden || Position(0, flags | swpNoZOrder);
            if (Position(previous, flags)) return true;
            previous = Win32.GetWindow(previous, gwHwndPrev);
        }
        return false;

        bool Position(nint after, uint placementFlags) =>
            Win32.SetWindowPos(window, after, 0, 0, 0, 0, placementFlags) != 0 &&
            (!hidden || Win32.IsWindowVisible(window) != 0);
    }

    public void Dispose()
    {
        Win32.DestroyWindow(Handle);
        Windows.Remove(Handle);
    }
}

public sealed class WindowSynchronizationContext(nint window, uint dispatchMessage) : SynchronizationContext
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
    public override void Post(SendOrPostCallback callback, object? state)
    {
        _pending.Enqueue((callback, state));
        Win32.PostMessage(window, dispatchMessage, 0, 0);
    }
    public void Dispatch()
    {
        while (_pending.TryDequeue(out var work)) work.Callback(work.State);
    }
}
