using System.ComponentModel;

namespace DeskContainer.Windows;

public sealed unsafe class GroupBitmap : IDisposable
{
    private readonly nint _bitmap, _previous, _bits;
    private readonly int _length;
    public nint Dc { get; }
    internal nint Bitmap => _bitmap;
    internal nint Bits => _bits;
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
