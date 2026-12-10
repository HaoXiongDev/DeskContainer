using DeskContainer.Windows;

namespace DeskContainer.App;

// The catalog owns the icon. Mouse capture keeps the catalog stable until this window is disposed.
internal sealed class GroupItemDragPreview : IDisposable
{
    private readonly NativeWindow _window;
    private readonly DesktopItemVisual? _visual;
    private readonly string? _label;
    private readonly Win32.Point _size, _offset;

    public GroupItemDragPreview(DesktopItemVisual? visual, Win32.Point point, int size)
        : this(visual, null, point, new(size, size), new(12, 12))
    {
    }

    public GroupItemDragPreview(string label, Win32.Point point, Win32.Point size, Win32.Point offset)
        : this(null, label, point, size, offset)
    {
    }

    private GroupItemDragPreview(DesktopItemVisual? visual, string? label, Win32.Point point, Win32.Point size, Win32.Point offset)
    {
        _visual = visual;
        _label = label;
        _size = size;
        _offset = offset;
        // Layered, transparent to hit testing, topmost, tool window, and never activated.
        _window = new NativeWindow("", 0x80000000, 0x080800A8,
            new(point.X + offset.X, point.Y + offset.Y, size.X, size.Y), 0, Procedure, AppLog.WindowProcedureFailed);
        if (Win32.SetLayeredWindowAttributes(_window.Handle, 0xFF00FF, 190, 3) == 0)
        {
            _window.Dispose();
            throw new InvalidOperationException("无法创建拖动预览。");
        }
        Win32.ShowWindow(_window.Handle, 4);
    }

    public void Move(Win32.Point point) =>
        Win32.SetWindowPos(_window.Handle, -1, point.X + _offset.X, point.Y + _offset.Y, 0, 0, 0x11);

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        if (message == 0x0084) return -1; // HTTRANSPARENT
        if (message == 0x0021) return 3; // MA_NOACTIVATE
        if (message != 0x000F) return null;
        nint dc = Win32.BeginPaint(_window.Handle, out var paint);
        nint brush = Win32.CreateSolidBrush(_label is null ? 0xFF00FFu : 0x404040u);
        try
        {
            var rect = new Win32.Rect(0, 0, _size.X, _size.Y);
            Win32.FillRect(dc, in rect, brush);
            if (_visual is not null)
                Win32.DrawIconEx(dc, 0, 0, _visual.Icon, _size.X, _size.Y, 0, 0, 3);
            if (_label is not null)
            {
                Win32.SetBkMode(dc, 1);
                Win32.SetTextColor(dc, 0xFFFFFF);
                var text = new Win32.Rect(5, 0, _size.X - 10, _size.Y);
                Win32.DrawText(dc, _label, _label.Length, ref text, 0x8825);
            }
        }
        finally { Win32.DeleteObject(brush); Win32.EndPaint(_window.Handle, in paint); }
        return 0;
    }

    public void Dispose() => _window.Dispose();
}
