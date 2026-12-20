using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Holds a temporary pixel-exact layered copy of a window while its underlying
// DirectComposition host HWND changes origin, avoiding blank or double-blended frames.
public sealed partial class LayeredSnapshotWindow : IDisposable
{
    private readonly NativeWindow _window;
    private bool _visible;
    public nint Handle => _window.Handle;

    public LayeredSnapshotWindow(Action<Exception> reportFailure)
    {
        const uint popup = 0x80000000;
        const uint extendedStyle = 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000; // LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE
        _window = new NativeWindow("", popup, extendedStyle, new(0, 0, 1, 1), 0, Procedure, reportFailure);
    }

    public bool Show(nint aboveTarget, Win32.Rect bounds, ReadOnlySpan<byte> bgraPixels, byte opacity = 255)
    {
        if (!Present(_window.Handle, bounds, bgraPixels, opacity)) return false;
        if (aboveTarget != 0 && Win32.IsWindow(aboveTarget) != 0 && !_window.PlaceAbove(aboveTarget))
        {
            Hide();
            return false;
        }
        _visible = true;
        return true;
    }

    public bool ShowBelow(nint target, Win32.Rect bounds, ReadOnlySpan<byte> bgraPixels, byte opacity = 255)
    {
        if (!Present(_window.Handle, bounds, bgraPixels, opacity)) return false;
        if (target != 0 && Win32.IsWindow(target) != 0 &&
            Win32.SetWindowPos(_window.Handle, target, 0, 0, 0, 0, 0x0053u) == 0)
        {
            Hide();
            return false;
        }
        _visible = true;
        return true;
    }

    public static unsafe bool Present(nint window, Win32.Rect bounds, ReadOnlySpan<byte> bgraPixels, byte opacity = 255)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        int byteCount = checked(bounds.Width * bounds.Height * 4);
        if (bgraPixels.Length < byteCount) return false;

        nint screen = 0, memory = 0, dib = 0, previous = 0;
        try
        {
            screen = GetDC(0);
            if (screen == 0) return false;
            memory = Win32.CreateCompatibleDc(screen);
            if (memory == 0) return false;
            var header = new DibHeader
            {
                Size = (uint)sizeof(DibHeader),
                Width = bounds.Width,
                Height = -bounds.Height,
                Planes = 1,
                Bits = 32,
            };
            dib = CreateDibSection(memory, in header, 0, out nint bits, 0, 0);
            if (dib == 0 || bits == 0) return false;
            previous = Win32.SelectObject(memory, dib);
            if (previous == 0 || previous == -1) return false;
            bgraPixels[..byteCount].CopyTo(new Span<byte>((void*)bits, byteCount));

            var destination = new Win32.Point(bounds.Left, bounds.Top);
            var size = new Win32.Point(bounds.Width, bounds.Height);
            var source = new Win32.Point(0, 0);
            var blend = new BlendFunction(0, 0, opacity, 1); // AC_SRC_OVER, AC_SRC_ALPHA
            const uint ulwAlpha = 2;
            return UpdateLayeredWindow(window, screen, in destination, in size, memory, in source, 0, in blend, ulwAlpha) != 0;
        }
        finally
        {
            if (previous != 0 && previous != -1) Win32.SelectObject(memory, previous);
            if (dib != 0) Win32.DeleteObject(dib);
            if (memory != 0) Win32.DeleteDc(memory);
            if (screen != 0) ReleaseDC(0, screen);
        }
    }

    public void Hide()
    {
        if (!_visible) return;
        Win32.ShowWindow(_window.Handle, 0);
        _visible = false;
    }

    public void Dispose()
    {
        Hide();
        _window.Dispose();
    }

    private static nint? Procedure(uint message, nuint wp, nint lp) => message switch
    {
        0x0084 => -1, // HTTRANSPARENT
        0x0021 => 3, // MA_NOACTIVATE
        0x0010 => 0, // WM_CLOSE
        _ => null,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct DibHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct BlendFunction(byte blendOp, byte blendFlags, byte sourceConstantAlpha, byte alphaFormat)
    {
        public readonly byte BlendOp = blendOp;
        public readonly byte BlendFlags = blendFlags;
        public readonly byte SourceConstantAlpha = sourceConstantAlpha;
        public readonly byte AlphaFormat = alphaFormat;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection")]
    private static partial nint CreateDibSection(nint dc, in DibHeader header, uint usage, out nint pixels, nint section, uint offset);
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int UpdateLayeredWindow(nint window, nint dstDc, in Win32.Point dst, in Win32.Point size,
        nint srcDc, in Win32.Point src, uint colorKey, in BlendFunction blend, uint flags);
}
