using System.ComponentModel;

namespace DeskContainer.Windows;

public sealed unsafe class GroupBitmap : IDisposable
{
    private readonly nint _bitmap, _previous, _bits;
    private readonly int _length;
    public nint Dc { get; }
    public Span<uint> Pixels => new((void*)_bits, _length);

    public GroupBitmap(int width, int height)
    {
        _length = checked(width * height);
        Dc = Win32.CreateCompatibleDc(0);
        if (Dc == 0) throw new Win32Exception("无法创建设备上下文。");
        _bitmap = Win32.CreateArgbBitmap(Dc, width, height, out _bits);
        if (_bitmap == 0)
        {
            Win32.DeleteDc(Dc);
            throw new Win32Exception("无法创建分组绘制缓冲。");
        }
        _previous = Win32.SelectObject(Dc, _bitmap);
    }

    public void Dispose()
    {
        Win32.SelectObject(Dc, _previous);
        Win32.DeleteObject(_bitmap);
        Win32.DeleteDc(Dc);
    }
}

public sealed unsafe class DockBitmap : IDisposable
{
    private readonly nint _bitmap, _previous, _bits;
    public nint Dc { get; }
    public int Width { get; }
    public int Height { get; }
    public Span<uint> Pixels => new((void*)_bits, Width * Height);

    public DockBitmap(int width, int height)
    {
        Width = width;
        Height = height;
        Dc = Win32.CreateCompatibleDc(0);
        if (Dc == 0) throw new Win32Exception("无法创建 Dock 绘图上下文。");
        _bitmap = Win32.CreateArgbBitmap(Dc, width, height, out _bits);
        if (_bitmap != 0) _previous = Win32.SelectObject(Dc, _bitmap);
        if (_bitmap != 0 && _previous != 0 && _previous != -1) return;
        if (_bitmap != 0) Win32.DeleteObject(_bitmap);
        Win32.DeleteDc(Dc);
        throw new Win32Exception("无法创建 Dock 位图。");
    }

    public void Dispose()
    {
        Win32.SelectObject(Dc, _previous);
        Win32.DeleteObject(_bitmap);
        Win32.DeleteDc(Dc);
    }
}
