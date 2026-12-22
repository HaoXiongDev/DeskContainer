using System.Runtime.InteropServices;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;

namespace DeskContainer.App;

internal sealed class DesktopIconLayer : IDisposable
{
    private readonly ApplicationHost _host;
    private readonly DesktopSurfaceWindow _window;
    private readonly DesktopAutomation _automation;
    private readonly record struct CellAppearance(DesktopItemVisual? Visual, bool Selected, bool Focused,
        bool Hovered, bool Cut, bool DesktopFocused, int Width, int Height, int IconSize, int LineHeight);
    private sealed record PaintedCell(DesktopIconCanvas Canvas, CellAppearance Appearance, GroupItemGrid.IconHitArea HitArea);
    private readonly DesktopDropTarget _drop;
    private readonly ContainerVisual _icons;
    private readonly ShapeVisual _marquee;
    private readonly CompositionRectangleGeometry _marqueeBounds;
    private readonly CompositionSpriteShape _marqueeShape;
    private readonly CompositionColorBrush _marqueeFill, _marqueeStroke;
    private readonly Dictionary<string, PaintedCell> _paint = new(StringComparer.OrdinalIgnoreCase);
    private bool _ready, _trackingMouse, _forceRedraw;
    private Win32.Point? _rightPress;
    private readonly DispatcherQueueTimer _toolTipTimer;
    private readonly DesktopTouchGesture _touch = new();
    private readonly DesktopToolTip _toolTip;
    private string? _toolTipName;

    public LayoutMonitor Monitor { get; }
    public nint Handle => _window.Handle;
    public Task WhenRendered() => _window.WhenRendered();

    public DesktopIconLayer(ApplicationHost host, LayoutMonitor monitor)
    {
        _host = host;
        Monitor = monitor;
        _window = new DesktopSurfaceWindow("DeskContainer · 桌面图标", 0x80,
            monitor.WorkArea.ToWin32(), 0, Procedure, AppLog.WindowProcedureFailed);
        _toolTip = new(Handle);
        _automation = new DesktopAutomation(Handle);
        _icons = _window.Surface.Compositor.CreateContainerVisual();
        _window.Surface.Children.InsertAtTop(_icons);
        var compositor = _window.Surface.Compositor;
        _marquee = compositor.CreateShapeVisual();
        _marqueeBounds = compositor.CreateRectangleGeometry();
        _marqueeBounds.Offset = new(0.5f, 0.5f);
        _marqueeShape = compositor.CreateSpriteShape(_marqueeBounds);
        _marqueeFill = compositor.CreateColorBrush(CompositionInk.ColorOf(0x305093A0));
        _marqueeStroke = compositor.CreateColorBrush(CompositionInk.ColorOf(0xC06AC0FF));
        _marqueeShape.FillBrush = _marqueeFill;
        _marqueeShape.StrokeBrush = _marqueeStroke;
        _marqueeShape.StrokeThickness = 1;
        _marquee.Shapes.Add(_marqueeShape);
        _marquee.IsVisible = false;
        _window.Surface.Children.InsertAtTop(_marquee);
        _toolTipTimer = _window.Dispatcher.CreateTimer();
        _toolTipTimer.Interval = TimeSpan.FromMilliseconds(600);
        _toolTipTimer.IsRepeating = false;
        _toolTipTimer.Tick += (_, _) => ShowHoveredToolTip();
        try
        {
            _drop = new DesktopDropTarget(Handle, host.DesktopDropEffect, host.AcceptDesktopDrop, AppLog.DropFailed,
                point => host.DesktopDropItemAt(this, point), host.DesktopExternalDrop, itemResolveDelayMs: 90)
            {
                BeginFileTransfer = host.BeginDesktopTransfer,
            };
        }
        catch
        {
            _window.Dispose();
            throw;
        }
    }

    public bool PlaceAbove(nint below) => _ready && _window.PlaceAbove(below);

    public void Hide()
    {
        SetToolTipTarget(null);
        Win32.ShowWindow(Handle, 0);
    }

    public bool Draw(IReadOnlyList<DesktopIconCell> cells, DesktopSelection selection, LayoutRect? marquee)
        => Draw(cells, selection, marquee, selectionOnly: false);

    internal void UpdateSelection(DesktopSelection selection, LayoutRect marquee)
        => Draw(selection.Cells, selection, marquee, selectionOnly: true);

    private bool Draw(IReadOnlyList<DesktopIconCell> cells, DesktopSelection selection, LayoutRect? marquee, bool selectionOnly)
    {
        bool forceRedraw = _forceRedraw;
        if (!selectionOnly) _forceRedraw = false;
        var area = Monitor.WorkArea;
        var metrics = _host.GetLooseIconMetrics(Monitor.Dpi);
        int Scale(int value) => LayoutScale.ToPixels(value, Monitor.Dpi);
        if (!selectionOnly)
        {
            var names = cells.Select(cell => cell.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string name in _paint.Keys.Where(name => !names.Contains(name)).ToArray())
                RemoveCell(name);
        }

        bool desktopFocused = _host.HasDesktopFocus;
        foreach (var cell in cells)
        {
            // A marquee cannot change the layout or the automation tree.
            _paint.TryGetValue(cell.Name, out var item);
            if (selectionOnly && item is null) continue;
            int width = Math.Min(area.Width, cell.Bounds.Width);
            int height = cell.Bounds.Height;
            bool focused = desktopFocused && StringComparer.OrdinalIgnoreCase.Equals(cell.Name, selection.Focus);
            bool selected = selection.Contains(cell.Name);
            if (selectionOnly && item is not null && item.Appearance.Selected == selected &&
                item.Appearance.Focused == focused && item.Appearance.DesktopFocused == desktopFocused) continue;
            bool hovered = _host.IsDesktopHovered(cell.Name);
            bool cut = _host.IsDesktopCut(cell.Name);
            bool expand = selected && focused;
            if (expand) height += 2 * metrics.Font.LineHeight;
            height = Math.Min(height, area.Bottom - cell.Bounds.Top);
            if (width <= 0 || height <= 0)
            {
                RemoveCell(cell.Name);
                continue;
            }
            var visual = _host.FindLooseVisual(cell.Name, metrics.Geometry.IconSize);
            var appearance = new CellAppearance(visual, selected, focused, hovered, cut, desktopFocused,
                width, height, metrics.Geometry.IconSize, metrics.Font.LineHeight);
            if (item is null)
            {
                item = new(new DesktopIconCanvas(_host, this, cell.Name, _automation), default, default);
                item.Canvas.Attach(_icons);
                _paint.Add(cell.Name, item);
            }
            if (forceRedraw || item.Appearance != appearance || item.Canvas.NeedsRedraw)
            {
                GroupItemGrid.IconHitArea hitArea = default;
                item.Canvas.Draw(width, height, ink =>
                {
                    var bounds = new Win32.Rect(0, 0, width, height);
                    uint highlight = selected ? desktopFocused ? 0x30FFFFFFu : 0x24FFFFFFu : hovered ? 0x18FFFFFFu : 0;
                    if (focused && !selected)
                    {
                        ink.Line(new(1, 1), new(width - 1, 1), 1, 0xD0FFFFFF);
                        ink.Line(new(1, height - 1), new(width - 1, height - 1), 1, 0xD0FFFFFF);
                    }
                    hitArea = GroupItemGrid.PaintIcon(ink, bounds, metrics, Scale, cell.Name, visual,
                        cut ? 0.5f : 1, expand ? 4 : 2, highlight, measureHitArea: true,
                        layoutStyle: GroupItemGrid.IconLayoutStyle.Desktop);
                });
                _paint[cell.Name] = item with { Appearance = appearance, HitArea = hitArea };
            }
            item.Canvas.Automation.Update(visual?.DisplayName ?? Path.GetFileName(cell.Name), visual?.TypeName,
                selected, focused, new(cell.Bounds.Left, cell.Bounds.Top, width, height));
            item.Canvas.Visual.Offset = new(cell.Bounds.Left - area.Left, cell.Bounds.Top - area.Top, 0);
            if (expand)
            {
                _icons.Children.Remove(item.Canvas.Visual);
                _icons.Children.InsertAtTop(item.Canvas.Visual);
            }
        }

        UpdateMarquee(marquee);
        if (!selectionOnly) _automation.Update(_paint.Values.Select(item => item.Canvas.Automation).ToArray());
        return _ready = true;
    }

    internal void UpdateMarquee(LayoutRect? marquee)
    {
        var area = Monitor.WorkArea;
        if (marquee is not { } box || !box.Overlaps(area))
        {
            _marquee.IsVisible = false;
            return;
        }

        _marquee.Offset = new(box.Left - area.Left, box.Top - area.Top, 0);
        _marquee.Size = new(box.Width, box.Height);
        _marqueeBounds.Size = new(Math.Max(0, box.Width - 1), Math.Max(0, box.Height - 1));
        _marquee.IsVisible = true;
    }

    internal void EnqueueAccessibleCommand(Action command) => _window.Dispatcher.TryEnqueue(() => command());

    internal bool IsItemHit(DesktopIconCell cell, GridPoint point) =>
        _paint.TryGetValue(cell.Name, out var item) &&
        item.HitArea.Contains(new(point.X - cell.Bounds.Left, point.Y - cell.Bounds.Top));

    private void RemoveCell(string name)
    {
        if (!_paint.Remove(name, out var item)) return;
        if (StringComparer.OrdinalIgnoreCase.Equals(name, _toolTipName)) SetToolTipTarget(null);
        item.Canvas.Dispose();
    }

    internal void InvalidateCells() => _forceRedraw = true;

    private void ClearCells()
    {
        foreach (string name in _paint.Keys.ToArray()) RemoveCell(name);
    }

    internal void SetToolTipTarget(string? name)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(name, _toolTipName)) return;
        _toolTipTimer.Stop();
        _toolTip.Hide();
        _toolTipName = name;
        if (name is not null) _toolTipTimer.Start();
    }

    private void ShowHoveredToolTip()
    {
        _toolTipTimer.Stop();
        if (_toolTipName is not { } name || _host.Busy || !_paint.TryGetValue(name, out var item) ||
            Win32.GetCursorPos(out var pointer) == 0 || !_window.IsInputAt(pointer)) return;
        var area = Monitor.WorkArea;
        var local = new GridPoint(pointer.X - area.Left - (int)item.Canvas.Visual.Offset.X,
            pointer.Y - area.Top - (int)item.Canvas.Visual.Offset.Y);
        if (!item.HitArea.Contains(local)) return;
        string label = item.Appearance.Visual?.DisplayName ?? Path.GetFileName(name);
        string? type = item.Appearance.Visual?.TypeName;
        _toolTip.Show(string.IsNullOrEmpty(type) ? label : $"{label}\n{type}", pointer, area.ToWin32(), Monitor.Dpi);
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        if (message is 0x0245 or 0x0246 or 0x0247 or 0x024C && HandleTouch(message, (uint)wp & 0xFFFF, lp)) return 0;
        switch (message)
        {
            case 0x003D when lp == -25: return _automation?.GetObject(wp, lp); // WM_GETOBJECT / UiaRootObjectId
            case 0x02E0: // WM_DPICHANGED
                _host.RequestDesktopDisplayRefresh();
                break;
            case 0x0015: // WM_SYSCOLORCHANGE
            case 0x031A: // WM_THEMECHANGED
                InvalidateCells();
                _host.RequestDesktopRedraw();
                break;
            case 0x0046 when _ready: // WM_WINDOWPOSCHANGING
                // Keep click activation from raising the whole icon layer. Explicit desktop placement uses SWP_NOACTIVATE.
                var position = (Win32.WindowPosition*)lp;
                if ((position->Flags & 0x10) == 0) position->Flags |= 0x4; // SWP_NOZORDER
                break;
            case 0x0006:
                _host.DesktopActivationChanged(this, (wp & 0xFFFF) != 0);
                break;
            case 0x0021: return 1; // MA_ACTIVATE: activate without eating the first click.
            case 0x0008:
                _host.DesktopActivationChanged(this, false);
                if (Win32.GetCapture() == Handle && Win32.GetAsyncKeyState(DesktopMouse.PrimaryVirtualKey) >= 0)
                    _host.DesktopRelease();
                break;
            case 0x0201 when DesktopMouse.TryGetScreenPoint(Handle, lp, out var start):
                SetToolTipTarget(null);
                _host.DesktopPress(this, start);
                return 0;
            case 0x0200 when Win32.GetCapture() == Handle && DesktopMouse.TryGetScreenPoint(Handle, lp, out var cursor):
                _host.DesktopMotion(cursor);
                return 0;
            case 0x0200 when DesktopMouse.TryGetScreenPoint(Handle, lp, out var hover):
                if (_rightPress is { } rightStart && DesktopMouse.IsOutsideDragArea(rightStart, hover, Monitor.Dpi))
                {
                    _rightPress = null;
                    if ((wp & 2) != 0) _host.DesktopRightDrag(this, rightStart);
                    return 0;
                }
                if (!_trackingMouse) _trackingMouse = _window.TrackMouseLeave();
                _host.DesktopHover(this, hover);
                return 0;
            case 0x02A3:
                _trackingMouse = false;
                _host.DesktopHover(this, null);
                return 0;
            case 0x0202:
                _host.DesktopRelease(DesktopMouse.TryGetScreenPoint(Handle, lp, out var release) ? release : null);
                return 0;
            case 0x0203 when DesktopMouse.TryGetScreenPoint(Handle, lp, out var open):
                _host.DesktopDoubleClick(this, open);
                return 0;
            case 0x0204:
            case 0x0206: // Treat the second right click as another press after enabling CS_DBLCLKS.
                SetToolTipTarget(null);
                _rightPress = DesktopMouse.TryGetScreenPoint(Handle, lp, out var right) ? right : null;
                return 0;
            case 0x0205:
                var startPoint = _rightPress;
                _rightPress = null;
                if (startPoint is { } down && DesktopMouse.TryGetScreenPoint(Handle, lp, out var menu) &&
                    !DesktopMouse.IsOutsideDragArea(down, menu, Monitor.Dpi))
                    _host.DesktopContext(this, menu, keyboard: false);
                return 0;
            case 0x020A when (wp & 0x0008) != 0: // Ctrl + wheel
                SetToolTipTarget(null);
                _host.DesktopZoom(unchecked((short)(wp >> 16)));
                return 0;
            case 0x0100 when Win32.GetForegroundWindow() == Handle:
                SetToolTipTarget(null);
                if (_host.DesktopKey(this, (int)wp)) return 0;
                break;
            case 0x0102 when Win32.GetForegroundWindow() == Handle: // WM_CHAR
                if (_host.DesktopTypeSearch((char)wp)) return 0;
                break;
            case 0x0104 when Win32.GetForegroundWindow() == Handle:
                if (wp == 0x79 && Win32.GetKeyState(0x10) < 0 && _host.DesktopKey(this, (int)wp)) return 0;
                if ((lp & (1 << 29)) != 0 && _host.DesktopKey(this, (int)wp, alt: true)) return 0;
                break;
            case 0x001F:
            case 0x0215:
                _rightPress = null;
                _host.CancelDesktopGesture(cancelMarquee: true);
                return 0;
            case 0x0010: return 0; // This surface is owned by the application host.
        }
        return null;
    }

    private bool HandleTouch(uint message, uint id, nint lp)
    {
        if (Win32.GetPointerType(id, out uint type) == 0 || type != 2) return false; // PT_TOUCH
        // WM_POINTER coordinates are already in screen pixels on a per-monitor aware window.
        var point = new GridPoint(unchecked((short)lp), unchecked((short)(lp >> 16)));
        long now = Environment.TickCount64;
        switch (message)
        {
            case 0x0246: _touch.Begin(id, point, now); SetToolTipTarget(null); break;
            case 0x0245: _touch.Move(id, point, Monitor.Dpi); break;
            case 0x0247:
                switch (_touch.End(id, point, Monitor.Dpi, now))
                {
                    case DesktopTouchGesture.ReleaseAction.Select: _host.DesktopTouchSelect(this, point); break;
                    case DesktopTouchGesture.ReleaseAction.Context: _host.DesktopContext(this, point.ToWin32(), keyboard: false); break;
                }
                break;
            case 0x024C: _touch.Cancel(id); break;
        }
        return true;
    }

    public void Dispose()
    {
        SetToolTipTarget(null);
        _toolTip.Dispose();
        _drop.Dispose();
        ClearCells();
        _automation.Update([]);
        _marquee.Dispose();
        _marqueeShape.Dispose();
        _marqueeBounds.Dispose();
        _marqueeFill.Dispose();
        _marqueeStroke.Dispose();
        _icons.Dispose();
        _window.Dispose();
    }
}
