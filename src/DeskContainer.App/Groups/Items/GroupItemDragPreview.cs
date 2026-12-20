using System.ComponentModel;
using DeskContainer.Windows;


namespace DeskContainer.App;

internal readonly record struct DragIcon(DesktopItemVisual? Visual, Win32.Rect Bounds, Win32.Point Origin,
    Win32.Rect Cell)
{
    public Win32.Point Offset => new(Bounds.Left - Origin.X, Bounds.Top - Origin.Y);
}

// The catalog owns the icon. Mouse capture keeps the catalog stable until the preview closes.
internal sealed class GroupItemDragPreview : IDisposable
{
    private readonly DesktopSurfaceWindow _window;
    private readonly CompositionCanvas _canvas;
    private readonly Win32.Point _offset;

    public GroupItemDragPreview(DragIcon icon, Win32.Point point)
        : this(icon.Visual, null, point, new(icon.Bounds.Width, icon.Bounds.Height), icon.Offset) { }

    public GroupItemDragPreview(string label, Win32.Point point, Win32.Point size, Win32.Point offset)
        : this(null, label, point, size, offset) { }

    private GroupItemDragPreview(DesktopItemVisual? visual, string? label,
        Win32.Point point, Win32.Point size, Win32.Point offset)
    {
        _offset = offset;
        _window = new DesktopSurfaceWindow("", 0x080000A8,
            new(point.X + offset.X, point.Y + offset.Y, size.X, size.Y), 0, Procedure, AppLog.WindowProcedureFailed);
        _canvas = new CompositionCanvas();
        _canvas.Visual.Opacity = 190 / 255f;
        try
        {
            ExcludeCursorFromWindow(size, offset);
            _canvas.Draw(size.X, size.Y, ink =>
            {
            var bounds = new Win32.Rect(0, 0, size.X, size.Y);
            if (visual is not null) ink.DrawIcon(visual, bounds);
            if (label is not null)
            {
                ink.Fill(bounds, 0xFF404040, 4);
                ink.DrawText(label, new(5, 0, size.X - 10, size.Y),
                    Math.Max(11, size.Y / 2f), 400, 0xFFFFFFFF, centered: true, middle: true);
            }
            });
            _canvas.Attach(_window.Surface);
        }
        catch
        {
            _canvas.Dispose();
            _window.Dispose();
            throw;
        }
        Win32.ShowWindow(_window.Handle, 4);
    }

    public void Move(Win32.Point point) =>
        Win32.SetWindowPos(_window.Handle, -1, point.X + _offset.X, point.Y + _offset.Y, 0, 0, 0x11);

    private void ExcludeCursorFromWindow(Win32.Point size, Win32.Point offset)
    {
        int x = -offset.X, y = -offset.Y;
        if (x < 0 || x >= size.X || y < 0 || y >= size.Y) return;
        // OLE must see the window under the cursor even when it is owned by another UI thread.
        nint visible = Win32.CreateRectRgn(0, 0, size.X, size.Y);
        nint hotspot = Win32.CreateRectRgn(x - 1, y - 1, x + 2, y + 2);
        try
        {
            if (visible == 0 || hotspot == 0 || Win32.CombineRgn(visible, visible, hotspot, 4) == 0 ||
                Win32.SetWindowRgn(_window.Handle, visible, 0) == 0)
                throw new Win32Exception("无法设置拖动预览的鼠标穿透区域。");
            visible = 0; // SetWindowRgn takes ownership.
        }
        finally
        {
            if (visible != 0) Win32.DeleteObject(visible);
            if (hotspot != 0) Win32.DeleteObject(hotspot);
        }
    }

    private static nint? Procedure(uint message, nuint wp, nint lp) => message switch
    {
        0x0084 => -1, // HTTRANSPARENT
        0x0021 => 3, // MA_NOACTIVATE
        _ => null,
    };

    public void Dispose()
    {
        _canvas.Dispose();
        _window.Dispose();
    }
}
