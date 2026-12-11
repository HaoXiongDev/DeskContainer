using System.Runtime.InteropServices;
using DeskContainer.Core;
using DeskContainer.Windows;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskContainer.App;

internal sealed class DesktopIconLayer : IDisposable
{
    private readonly ApplicationHost _host;
    private readonly DesktopSurfaceWindow _window;
    private readonly record struct CellAppearance(DesktopItemVisual? Visual, bool Selected, bool Focused,
        bool Hovered, bool Cut, bool DesktopFocused, int Width, int Height, int IconSize, int LineHeight);
    private sealed record PaintedCell(CompositionCanvas Canvas, CellAppearance Appearance);
    private readonly DesktopDropTarget _drop;
    private readonly Border _marquee = new()
    {
        IsVisible = false,
        IsHitTestVisible = false,
        BorderThickness = new Avalonia.Thickness(1),
        BorderBrush = CompositionInk.Brush(0xC06AC0FF),
        Background = CompositionInk.Brush(0x305093A0),
    };
    private readonly Dictionary<string, PaintedCell> _paint = new(StringComparer.OrdinalIgnoreCase);
    private bool _ready, _trackingMouse;
    private Win32.Point? _rightPress;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    public LayoutMonitor Monitor { get; }
    public nint Handle => _window.Handle;
    public Task WhenRendered() => _window.WhenRendered();

    public DesktopIconLayer(ApplicationHost host, LayoutMonitor monitor)
    {
        _host = host;
        Monitor = monitor;
        _window = new DesktopSurfaceWindow("DeskContainer · 桌面图标", 0x80,
            monitor.WorkArea.ToWin32(), 0, Procedure, AppLog.WindowProcedureFailed);
        _window.Surface.Children.Add(_marquee);
        _marquee.ZIndex = 2;
        try
        {
            _drop = new DesktopDropTarget(Handle, host.DesktopDropEffect, host.AcceptDesktopDrop, AppLog.DropFailed,
                host.DesktopDropItemAt, host.DesktopExternalDrop);
        }
        catch
        {
            _window.Dispose();
            throw;
        }
    }

    public bool PlaceAbove(nint below) => _ready && _window.PlaceAbove(below);

    public void Hide() => Win32.ShowWindow(Handle, 0);

    public bool Draw(IReadOnlyList<DesktopIconCell> cells, DesktopSelection selection, LayoutRect? marquee)
    {
        var area = Monitor.WorkArea;
        var metrics = _host.GetLooseIconMetrics(Monitor.Dpi);
        int Scale(int value) => LayoutScale.ToPixels(value, Monitor.Dpi);
        var names = cells.Select(cell => cell.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in _paint.Keys.Where(name => !names.Contains(name)).ToArray())
            RemoveCell(name);

        bool desktopFocused = _host.HasDesktopFocus;
        foreach (var cell in cells)
        {
            int width = Math.Min(area.Width, cell.Bounds.Width);
            int height = cell.Bounds.Height;
            bool focused = desktopFocused && StringComparer.OrdinalIgnoreCase.Equals(cell.Name, selection.Focus);
            bool selected = selection.Contains(cell.Name);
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
            if (!_paint.TryGetValue(cell.Name, out var item))
            {
                item = new(new CompositionCanvas(), default);
                _window.Surface.Children.Add(item.Canvas);
                _paint.Add(cell.Name, item);
            }
            if (item.Appearance != appearance || item.Canvas.NeedsRedraw)
            {
                item.Canvas.Draw(width, height, ink =>
                {
                    var bounds = new Win32.Rect(0, 0, width, height);
                    uint highlight = selected ? desktopFocused ? 0x30FFFFFFu : 0x24FFFFFFu : hovered ? 0x18FFFFFFu : 0;
                    if (focused && !selected)
                    {
                        ink.Line(new(1, 1), new(width - 1, 1), 1, 0xD0FFFFFF);
                        ink.Line(new(1, height - 1), new(width - 1, height - 1), 1, 0xD0FFFFFF);
                    }
                    GroupItemGrid.PaintIcon(ink, bounds, metrics, Scale, cell.Name, visual,
                        cut ? 0.5f : 1, expand ? 4 : 2, highlight);
                });
                _paint[cell.Name] = item with { Appearance = appearance };
            }
            Canvas.SetLeft(item.Canvas, cell.Bounds.Left - area.Left);
            Canvas.SetTop(item.Canvas, cell.Bounds.Top - area.Top);
            item.Canvas.ZIndex = expand ? 1 : 0;
        }

        _marquee.IsVisible = marquee.HasValue;
        if (marquee is { } box)
        {
            Canvas.SetLeft(_marquee, box.Left - area.Left);
            Canvas.SetTop(_marquee, box.Top - area.Top);
            _marquee.Width = box.Width;
            _marquee.Height = box.Height;
        }
        return _ready = true;
    }

    private void RemoveCell(string name)
    {
        if (!_paint.Remove(name, out var item)) return;
        _window.Surface.Children.Remove(item.Canvas);
        item.Canvas.Dispose();
    }

    private void ClearCells()
    {
        foreach (string name in _paint.Keys.ToArray()) RemoveCell(name);
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0015: // WM_SYSCOLORCHANGE
            case 0x001A: // WM_SETTINGCHANGE
            case 0x031A: // WM_THEMECHANGED
                ClearCells();
                _host.RequestDesktopRedraw();
                break;
            case 0x0046 when _ready: // WM_WINDOWPOSCHANGING
                // Keep click activation from raising the whole icon layer. Explicit desktop placement uses SWP_NOACTIVATE.
                var position = (WindowPosition*)lp;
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
                _host.DesktopPress(this, start);
                return 0;
            case 0x0200 when Win32.GetCapture() == Handle && DesktopMouse.TryGetScreenPoint(Handle, lp, out var cursor):
                _host.DesktopMotion(cursor);
                return 0;
            case 0x0200 when DesktopMouse.TryGetScreenPoint(Handle, lp, out var hover):
                if (_rightPress is { } rightStart && DesktopMouse.IsOutsideDragArea(rightStart, hover, Monitor.Dpi))
                    _rightPress = null;
                if (!_trackingMouse) _trackingMouse = Win32.TrackMouseLeave(Handle);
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
                _host.DesktopZoom(unchecked((short)(wp >> 16)));
                return 0;
            case 0x0100 when Win32.GetForegroundWindow() == Handle:
                if (_host.DesktopKey(this, (int)wp)) return 0;
                break;
            case 0x0104 when Win32.GetForegroundWindow() == Handle:
                if (wp == 0x79 && Win32.GetKeyState(0x10) < 0 && _host.DesktopKey(this, (int)wp)) return 0;
                if (_host.DesktopSystemKey((int)wp, (lp & (1 << 29)) != 0)) return 0;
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

    public void Dispose()
    {
        _drop.Dispose();
        ClearCells();
        _window.Dispose();
    }
}
