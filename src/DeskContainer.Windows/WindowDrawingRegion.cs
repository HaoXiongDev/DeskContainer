using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

/// <summary>A temporary drawing region for a window that starts without a custom region.</summary>
public sealed unsafe partial class WindowDrawingRegion : SafeHandleZeroOrMinusOneIsInvalid
{
    [LibraryImport("gdi32.dll")]
    private static partial uint GetRegionData(nint region, uint size, byte* destination);

    private WindowDrawingRegion(Win32.Rect bounds) : base(ownsHandle: true)
    {
        SetHandle(Win32.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
        if (IsInvalid) throw new InvalidOperationException("无法分配窗口绘制区域。");
    }

    public static WindowDrawingRegion? Create(nint window, IReadOnlyList<Win32.Rect> screenHoles)
    {
        if (screenHoles.Count == 0) return null;
        nint previous = Win32.SetThreadDpiAwarenessContext((nint)(-4));
        Win32.Rect bounds;
        try
        {
            if (Win32.GetWindowRect(window, out bounds) == 0 || bounds.Width <= 0 || bounds.Height <= 0)
                return null;
        }
        finally { if (previous != 0) Win32.SetThreadDpiAwarenessContext(previous); }

        var result = new WindowDrawingRegion(new(0, 0, bounds.Width, bounds.Height));
        try
        {
            foreach (var rect in screenHoles)
            {
                using var hole = new WindowDrawingRegion(new(rect.Left - bounds.Left, rect.Top - bounds.Top, rect.Width, rect.Height));
                const int difference = 4, emptyRegion = 1;
                if (Win32.CombineRgn(result.handle, result.handle, hole.handle, difference) <= emptyRegion)
                    throw new InvalidOperationException("无法从 Explorer 图标列表裁剪指定区域。");
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public string Signature()
    {
        uint bytes = GetRegionData(handle, 0, null);
        if (bytes == 0 || bytes > 8 * 1024 * 1024)
            throw new InvalidOperationException("无法读取窗口绘制区域。");
        var data = new byte[bytes];
        fixed (byte* pointer = data)
            if (GetRegionData(handle, bytes, pointer) != bytes)
                throw new InvalidOperationException("窗口绘制区域读取不完整。");
        return Convert.ToHexString(SHA256.HashData(data));
    }

    public static string? ReadSignature(nint window)
    {
        using var current = new WindowDrawingRegion(default);
        return Win32.GetWindowRgn(window, current.handle) == 0 ? null : current.Signature();
    }

    public bool Apply(nint window)
    {
        if (IsClosed || IsInvalid) return false;
        if (Win32.SetWindowRgn(window, handle, 1) == 0) return false;
        SetHandleAsInvalid(); // User32 owns the region after a successful call.
        return true;
    }

    protected override bool ReleaseHandle() => Win32.DeleteObject(handle) != 0;
}
