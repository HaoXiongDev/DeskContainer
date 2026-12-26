using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed partial class SurfaceInputWindow : IDisposable
{
    private readonly nint _parent;
    private readonly NativeWindow _input;
    public nint Handle => _input.Handle;

    public SurfaceInputWindow(nint parent, Action<Exception> reportFailure)
    {
        _parent = parent;
        // The site reserves an input surface even when disabled. Place a
        // virtually transparent Win32 child above it to own native hit testing.
        _input = new NativeWindow("", 0x40000000, 0x00080000,
            new(0, 0, 1, 1), parent, InputMessage, reportFailure);
        if (SetLayeredWindowAttributes(_input.Handle, 0, 1, 2) == 0)
        {
            _input.Dispose();
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        Resize();
    }

    // A child cannot receive drops outside its parent's rounded window region.
    public static NativeWindow CreateDropStrip(nint owner, Action<Exception> reportFailure)
    {
        const uint popup = 0x80000000, layered = 0x80000, toolWindow = 0x80, noActivate = 0x08000000;
        var strip = new NativeWindow("", popup, layered | toolWindow | noActivate,
            new(0, 0, 1, 1), owner, (message, _, _) => message == 0x21 ? 3 : null, reportFailure);
        if (SetLayeredWindowAttributes(strip.Handle, 0, 1, 2) != 0) return strip;
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        strip.Dispose();
        throw error;
    }

    public void Dispose() => _input.Dispose();

    public void Resize()
    {
        if (_input is not null && Win32.GetClientRect(_parent, out var bounds) != 0)
            Win32.SetWindowPos(_input.Handle, 0, 0, 0, bounds.Width, bounds.Height, 0x50);
    }

    private nint? InputMessage(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x000F: // WM_PAINT
                if (_input is null) return null;
                nint dc = Win32.BeginPaint(_input.Handle, out var paint);
                Win32.FillRect(dc, in paint.Rectangle, GetStockObject(4));
                Win32.EndPaint(_input.Handle, in paint);
                return 0;
            case 0x0007: // WM_SETFOCUS
                SetFocus(_parent);
                return 0;
            case 0x0200:
                if (_input is not null) Win32.TrackMouseLeave(_input.Handle);
                goto case 0x02A3;
            case 0x02A3:
            case 0x0020: // WM_SETCURSOR
            case 0x0084:
            case 0x0021:
            case >= 0x0201 and <= 0x020E:
            case 0x0245 or 0x0246 or 0x0247 or 0x024C:
                return Win32.SendMessage(_parent, message, wp, lp);
            default:
                return null;
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint window);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int objectId);
}
