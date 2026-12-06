using DeskContainer.Windows;

namespace DeskContainer.App;

internal readonly record struct DesktopIconCell(string Name, Win32.Rect Bounds);

internal sealed class DesktopIconLayer : IDisposable
{
    private readonly ApplicationHost _host;
    private readonly NativeWindow _window;
    private readonly LayeredGroupSurface _surface = new();
    private IReadOnlyList<DesktopIconCell> _items = [];
    private string? _selected, _dragItem;
    private Win32.Point _dragOrigin;
    private GroupItemDragPreview? _dragPreview;
    private GroupItemGrid.Metrics _metrics;
    private bool _ready;

    public DesktopMonitor Monitor { get; }
    public nint Handle => _window.Handle;
    public bool IsDragging => _dragItem is not null;
    public bool HasItems => _items.Count != 0;
    public string? SelectedItem => _selected;

    public DesktopIconLayer(ApplicationHost host, DesktopMonitor monitor)
    {
        _host = host;
        Monitor = monitor;
        _metrics = host.GetItemGridMetrics(monitor.Dpi);
        _window = new NativeWindow("DeskContainer Desktop Icons", 0x80000000, 0x08080080,
            monitor.WorkArea, host.Handle, Procedure);
    }

    public bool Update(IReadOnlyList<DesktopIconCell> items, bool refresh = false)
    {
        var metrics = _host.GetItemGridMetrics(Monitor.Dpi);
        if (!refresh && _ready && _metrics == metrics && _items.SequenceEqual(items)) return true;
        _metrics = metrics;
        _items = items;
        if (_selected is { } selected && !items.Any(item => string.Equals(item.Name, selected, StringComparison.OrdinalIgnoreCase)))
            _selected = null;
        if (items.Count != 0) return Render();
        _ready = true;
        Win32.ShowWindow(Handle, 0);
        return true;
    }

    public bool PlaceAbove(nint below) => _ready && _items.Count != 0 && GroupWindow.PlaceDesktopWindow(Handle, below);

    public void ClearSelection()
    {
        if (_selected is null || IsDragging) return;
        _selected = null;
        Render();
    }

    private int Scale(int value) => (int)Math.Round(value * Monitor.Dpi / 96d);

    private bool Render()
    {
        var bounds = Monitor.WorkArea;
        _ready = _surface.Render(Handle, bounds.Width, bounds.Height, 0, 0, 100, Monitor.Dpi, false,
            static _ => { }, (dc, _) =>
            {
                Win32.SetBkMode(dc, 1);
                nint previous = Win32.SelectObject(dc, _metrics.Font.DangerousGetHandle());
                try
                {
                    foreach (var item in _items)
                    {
                        if (string.Equals(_selected, item.Name, StringComparison.OrdinalIgnoreCase))
                            GroupItemGrid.Fill(dc, item.Bounds, 0x63513Cu);
                        GroupItemGrid.PaintIcon(dc, item.Bounds, _metrics, Scale, item.Name, _host.FindVisual(item.Name));
                    }
                }
                finally { if (previous != 0) Win32.SelectObject(dc, previous); }
            }, transparentInput: true);
        return _ready;
    }

    private string? Hit(nint location)
    {
        int x = (short)((long)location & 0xFFFF), y = (short)(((long)location >> 16) & 0xFFFF);
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var cell = _items[i];
            if (x >= cell.Bounds.Left && x < cell.Bounds.Right && y >= cell.Bounds.Top && y < cell.Bounds.Bottom)
                return cell.Name;
        }
        return null;
    }

    public void CancelDrag()
    {
        _dragItem = null;
        if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        Win32.KillTimer(Handle, 1);
        _dragPreview?.Dispose();
        _dragPreview = null;
    }

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x000F: // WM_PAINT
                Win32.BeginPaint(Handle, out var paint);
                Win32.EndPaint(Handle, in paint);
                return 0;
            case 0x0201: // WM_LBUTTONDOWN
                if (!_host.CanEdit || Hit(lp) is not { } selected) return 0;
                _selected = selected;
                Win32.SetForegroundWindow(Handle);
                Win32.GetCursorPos(out _dragOrigin);
                _dragItem = selected;
                Win32.SetCapture(Handle);
                Win32.SetTimer(Handle, 1, 40, 0);
                Render();
                return 0;
            case 0x0200 when IsDragging: // WM_MOUSEMOVE
                if (Win32.GetCursorPos(out var pointer) == 0) return 0;
                if (_dragPreview is null && (Math.Abs(pointer.X - _dragOrigin.X) >= Scale(4) ||
                    Math.Abs(pointer.Y - _dragOrigin.Y) >= Scale(4)))
                    _dragPreview = new GroupItemDragPreview(_host.FindVisual(_dragItem!), pointer, _metrics.IconSize);
                _dragPreview?.Move(pointer);
                return 0;
            case 0x0202: // WM_LBUTTONUP
                string? dropped = _dragPreview is not null ? _dragItem : null;
                CancelDrag();
                if (dropped is not null && Win32.GetCursorPos(out var end) != 0) _host.DropLooseIcon(dropped, end);
                return 0;
            case 0x0203: // WM_LBUTTONDBLCLK
                CancelDrag();
                if (Hit(lp) is { } name) _host.OpenItem(name);
                return 0;
            case 0x0205: // WM_RBUTTONUP
                CancelDrag();
                if (Hit(lp) is { } item && Win32.GetCursorPos(out var cursor) != 0)
                {
                    _selected = item;
                    Render();
                    _host.ShowMenu(null, item, cursor);
                }
                return 0;
            case 0x0100 when wp == 0x0D && _selected is not null: _host.OpenItem(_selected); return 0;
            case 0x0100 when wp == 0x1B:
            case 0x001F:
            case 0x0215:
                CancelDrag();
                return 0;
            case 0x0113:
                if (Win32.GetAsyncKeyState(0x01) >= 0 || Win32.GetAsyncKeyState(0x1B) < 0) CancelDrag();
                return 0;
        }
        return null;
    }

    public void Dispose()
    {
        CancelDrag();
        _window.Dispose();
        _surface.Dispose();
    }
}
