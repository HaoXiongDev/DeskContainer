using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

/// <summary>Owns a copy of a window drawing region until it is applied to a window.</summary>
public sealed unsafe partial class WindowDrawingRegion : SafeHandleZeroOrMinusOneIsInvalid
{
    private const int MaximumDataSize = 8 * 1024 * 1024;

    [LibraryImport("gdi32.dll")]
    private static partial uint GetRegionData(nint region, uint size, byte* destination);

    [LibraryImport("gdi32.dll")]
    private static partial nint ExtCreateRegion(nint transform, uint size, byte* data);

    private WindowDrawingRegion(Win32.Rect bounds) : this(Win32.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)) { }

    private WindowDrawingRegion(nint region) : base(ownsHandle: true)
    {
        SetHandle(region);
        if (IsInvalid) throw new InvalidOperationException("无法分配窗口绘制区域。");
    }

    public static WindowDrawingRegion? Create(nint window, IReadOnlyList<Win32.Rect> screenHoles) =>
        Create(window, screenHoles, original: null);

    public static WindowDrawingRegion? Create(nint window, IReadOnlyList<Win32.Rect> screenHoles, byte[]? original)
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

        var result = original is null
            ? new WindowDrawingRegion(new Win32.Rect(0, 0, bounds.Width, bounds.Height))
            : FromData(original);
        try
        {
            foreach (var rect in screenHoles)
            {
                using var hole = new WindowDrawingRegion(new Win32.Rect(rect.Left - bounds.Left, rect.Top - bounds.Top, rect.Width, rect.Height));
                const int difference = 4;
                if (Win32.CombineRgn(result.handle, result.handle, hole.handle, difference) == 0)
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

    public static WindowDrawingRegion FromData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > MaximumDataSize)
            throw new InvalidDataException("窗口绘制区域数据大小无效。");
        fixed (byte* pointer = data)
            return new WindowDrawingRegion(ExtCreateRegion(0, (uint)data.Length, pointer));
    }

    public string Signature() => Convert.ToHexString(SHA256.HashData(GetData()));

    public static string? ReadSignature(nint window) => SignatureOf(ReadData(window));

    public static string? SignatureOf(byte[]? data) => data is null ? null : Convert.ToHexString(SHA256.HashData(data));

    public static byte[]? ReadData(nint window)
    {
        using var current = new WindowDrawingRegion(default(Win32.Rect));
        nint previous = Win32.SetThreadDpiAwarenessContext((nint)(-4));
        try { return Win32.GetWindowRgn(window, current.handle) == 0 ? null : current.GetData(); }
        finally { if (previous != 0) Win32.SetThreadDpiAwarenessContext(previous); }
    }

    private byte[] GetData()
    {
        uint bytes = GetRegionData(handle, 0, null);
        if (bytes == 0 || bytes > MaximumDataSize)
            throw new InvalidOperationException("无法读取窗口绘制区域。");
        var data = new byte[bytes];
        fixed (byte* pointer = data)
            if (GetRegionData(handle, bytes, pointer) != bytes)
                throw new InvalidOperationException("窗口绘制区域读取不完整。");
        return data;
    }

    public bool Apply(nint window)
    {
        if (IsClosed || IsInvalid) return false;
        nint previous = Win32.SetThreadDpiAwarenessContext((nint)(-4));
        try
        {
            if (Win32.SetWindowRgn(window, handle, 1) == 0) return false;
            SetHandleAsInvalid(); // User32 owns the region after a successful call.
            return true;
        }
        finally { if (previous != 0) Win32.SetThreadDpiAwarenessContext(previous); }
    }

    protected override bool ReleaseHandle() => Win32.DeleteObject(handle) != 0;
}
