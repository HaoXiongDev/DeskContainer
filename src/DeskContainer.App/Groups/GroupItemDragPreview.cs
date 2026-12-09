using DeskContainer.Windows;

namespace DeskContainer.App;

// The catalog owns the icon. Mouse capture keeps the catalog stable until this window is disposed.
internal sealed class GroupItemDragPreview : IDisposable
{
    private readonly NativeWindow _window;
    private readonly DesktopItemVisual? _visual;
    private readonly int _size;

    public GroupItemDragPreview(DesktopItemVisual? visual, Win32.Point point, int size)
    {
        _visual = visual;
        _size = size;
        // Layered, transparent to hit testing, topmost, tool window, and never activated.
        _window = new NativeWindow("", 0x80000000, 0x080800A8,
            new(point.X + 12, point.Y + 12, size, size), 0, Procedure, AppLog.WindowProcedureFailed);
        if (Win32.SetLayeredWindowAttributes(_window.Handle, 0xFF00FF, 190, 3) == 0)
        {
            _window.Dispose();
            throw new InvalidOperationException("无法创建拖动图标预览。");
        }
        Win32.ShowWindow(_window.Handle, 4);
    }

    public void Move(Win32.Point point) =>
        Win32.SetWindowPos(_window.Handle, -1, point.X + 12, point.Y + 12, 0, 0, 0x11);

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        if (message == 0x0084) return -1; // HTTRANSPARENT
        if (message == 0x0021) return 3; // MA_NOACTIVATE
        if (message != 0x000F) return null;
        nint dc = Win32.BeginPaint(_window.Handle, out var paint);
        nint brush = Win32.CreateSolidBrush(0xFF00FF);
        try
        {
            var rect = new Win32.Rect(0, 0, _size, _size);
            Win32.FillRect(dc, in rect, brush);
            if (_visual is not null)
                Win32.DrawIconEx(dc, 0, 0, _visual.Icon, _size, _size, 0, 0, 3);
        }
        finally { Win32.DeleteObject(brush); Win32.EndPaint(_window.Handle, in paint); }
        return 0;
    }

    public void Dispose() => _window.Dispose();
}
