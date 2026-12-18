using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI;
using Microsoft.UI.Content;
using Microsoft.UI.Xaml.Hosting;

namespace DeskContainer.App;

internal sealed class WeatherWindow : IDisposable
{
    private readonly NativeWindow _window;
    private readonly DesktopWindowXamlSource _source;
    private readonly SurfaceInputWindow _input;
    private readonly WeatherWidget _widget;
    private CancellationTokenSource? _refresh;
    private readonly Func<bool> _canEdit;
    private readonly Func<LayoutRect[]> _groups;
    private readonly Func<GroupSnapSettings> _settings;
    private readonly Action<ComponentPlacement> _save;
    private IReadOnlyList<LayoutMonitor> _monitors = [];
    private LayoutMonitor? _monitor;
    private LayoutRect _bounds, _start;
    private GridPoint _origin;
    private GlowSide? _horizontal, _vertical;
    private GroupSnap? _snap;
    private int _gap;
    private LayoutRect[] _neighbors = [];

    public bool Dragging => _snap is not null;
    public LayoutRect? VisibleBounds => Win32.IsWindowVisible(Handle) != 0 ? _bounds : null;

    public nint Handle => _window.Handle;

    public WeatherWindow(Func<bool> canEdit, Func<LayoutRect[]> groups, Func<GroupSnapSettings> settings,
        Action<ComponentPlacement> save)
    {
        _canEdit = canEdit;
        _groups = groups;
        _settings = settings;
        _save = save;
        const uint popup = 0x80000000, noActivate = 0x08000000, toolWindow = 0x80, noRedirection = 0x00200000;
        _window = new NativeWindow("DeskContainer Weather", popup, noActivate | toolWindow | noRedirection,
            new(0, 0, 300, 180), 0, Procedure, AppLog.WindowProcedureFailed);
        try
        {
            _source = new DesktopWindowXamlSource();
            try
            {
                _source.Initialize(Win32Interop.GetWindowIdFromWindow(Handle));
                _widget = new WeatherWidget();
                _source.Content = _widget;
                _source.SiteBridge.ResizePolicy = ContentSizePolicy.ResizeContentToParentWindow;
                _source.SiteBridge.Show();
                _source.SiteBridge.Disable();
                _input = new SurfaceInputWindow(Handle, AppLog.WindowProcedureFailed);
            }
            catch
            {
                _source.Dispose();
                throw;
            }
        }
        catch
        {
            _window.Dispose();
            throw;
        }
    }

    public bool PlaceAbove(nint below, IReadOnlyList<LayoutMonitor> monitors, ComponentPlacement? saved)
    {
        if (Dragging) return _window.PlaceAbove(below);
        _monitors = monitors;
        var monitor = monitors.FirstOrDefault(m => m.Id == saved?.MonitorId) ??
            monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
        _monitor = monitor;
        var area = monitor.WorkArea;
        var preferred = saved?.Restore(monitor) ?? new LayoutRect(area.Right - Scale(324), area.Top + Scale(24),
            Scale(300), Scale(180));
        var settings = _settings();
        var free = ComponentPlacement.FindFree(preferred, area, _groups(), settings.Enabled ? Scale(settings.GapDip) : 0);
        if (free is not { } bounds)
        {
            Win32.ShowWindow(Handle, 0);
            return false;
        }
        Move(bounds);
        return _window.PlaceAbove(below);
    }

    private int Scale(int dip) => LayoutScale.ToPixels(dip, _monitor?.Dpi ?? 96);

    private void Move(LayoutRect bounds)
    {
        const uint noActivate = 0x10, noZOrder = 4;
        if (_bounds != bounds && Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top,
            bounds.Width, bounds.Height, noActivate | noZOrder) != 0) _bounds = bounds;
    }

    private (GlowSide? Horizontal, GlowSide? Vertical) Hit(GridPoint point)
    {
        int edge = Scale(10);
        return (point.X < _bounds.Left + edge ? GlowSide.Left : point.X >= _bounds.Right - edge ? GlowSide.Right : null,
            point.Y < _bounds.Top + edge ? GlowSide.Top : point.Y >= _bounds.Bottom - edge ? GlowSide.Bottom : null);
    }

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0005: _input?.Resize(); return 0;
            case 0x0010: return 0;
            case 0x0021: return 3; // MA_NOACTIVATE
            case 0x001F: // WM_CANCELMODE
            case 0x0215: // WM_CAPTURECHANGED
                if (Dragging) Finish(cancel: true);
                return 0;
            case 0x0020 or 0x0200 or 0x0201 or 0x0202:
                break;
            default: return null;
        }
        if (_monitor is null || Win32.GetCursorPos(out var cursor) == 0) return null;
        var point = cursor.ToLayout();
        if (message == 0x0020)
        {
            int shape = (Dragging ? (_horizontal, _vertical) : Hit(point)) switch
            {
                (null, null) => 32646,
                (_, null) => 32644,
                (null, _) => 32645,
                (GlowSide.Left, GlowSide.Top) or (GlowSide.Right, GlowSide.Bottom) => 32642,
                _ => 32643,
            };
            Win32.SetCursor(Win32.LoadCursor(0, shape));
            return 1;
        }
        if (message == 0x0201 && _canEdit())
        {
            Win32.SetCapture(Handle);
            if (Win32.GetCapture() != Handle) return 0;
            _start = _bounds;
            _origin = point;
            (_horizontal, _vertical) = Hit(point);
            _neighbors = _groups();
            var settings = _settings();
            _gap = settings.Enabled ? Scale(settings.GapDip) : 0;
            _snap = new GroupSnap(_neighbors, _monitors, settings);
        }
        else if (_snap is { } snap)
        {
            if (point == _origin && _bounds == _start)
            {
                if (message == 0x0202) Finish(cancel: true);
                return 0;
            }
            if (_horizontal is null && _vertical is null)
            {
                var monitor = _monitors.FirstOrDefault(m => m.WorkArea.Contains(point)) ?? _monitor;
                Move(snap.Apply(GroupPlacement.DragBounds(_start, _origin, point, (double)monitor.Dpi / _monitor.Dpi)));
            }
            else
            {
                GridPoint minimum = new(Scale(240), Scale(160));
                var bounds = GroupPlacement.ResizeBounds(_start, new(point.X - _origin.X, point.Y - _origin.Y),
                    minimum, _horizontal, _vertical);
                bounds = snap.ApplyResize(bounds, _horizontal, _vertical, minimum.X, minimum.Y);
                Move(ComponentPlacement.LimitResize(_start, bounds, _monitor.WorkArea, _neighbors, _gap));
            }
            if (message == 0x0202) Finish(cancel: false);
        }
        return 0;
    }

    private void Finish(bool cancel)
    {
        _snap = null;
        if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        var monitor = _monitors.FirstOrDefault(m => m.WorkArea.Contains(_bounds.Center)) ?? _monitor!;
        var fitted = ComponentPlacement.Fit(_bounds, monitor.WorkArea);
        if (cancel || _groups().Any(fitted.Overlaps))
        {
            Move(_start);
            return;
        }
        Move(fitted);
        _monitor = monitor;
        if (_bounds != _start) _save(ComponentPlacement.Store(_bounds, monitor));
    }

    public void Query(string city)
    {
        StopRefresh();
        _refresh = new CancellationTokenSource();
        _ = _widget.RefreshAsync(city, _refresh.Token);
    }

    private void StopRefresh()
    {
        _refresh?.Cancel();
        _refresh?.Dispose();
        _refresh = null;
    }

    public void Dispose()
    {
        StopRefresh();
        if (Dragging) Finish(cancel: true);
        _input.Dispose();
        _source.Dispose();
        _window.Dispose();
    }
}
