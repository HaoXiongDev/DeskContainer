using System.Runtime.InteropServices;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class DesktopIconLayer : IDisposable
{
    private readonly ApplicationHost _host;
    private readonly NativeWindow _window;
    private readonly record struct SelectionState(bool Selected, bool Active, bool Hovered);
    private sealed record PaintedCell(DesktopItemVisual? Visual, SelectionState State, bool Focused, bool Cut, uint[] Pixels);
    private readonly DesktopDropTarget _drop;
    private readonly Dictionary<string, PaintedCell> _paint = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(SelectionState State, int Height), uint[]> _selectionBackgrounds = [];
    private DesktopSelectionTheme? _selectionTheme;
    private DesktopIconFont? _font;
    private GroupBitmap? _frame, _black, _white;
    private byte[] _horizontalShadow = [], _labelShadow = [];
    private readonly byte[] _shadowFalloff;
    private int _cellWidth, _cellHeight, _paintHeight;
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

    public DesktopIconLayer(ApplicationHost host, LayoutMonitor monitor)
    {
        _host = host;
        Monitor = monitor;
        _shadowFalloff = TextShadowMask.CreateFalloff(monitor.Dpi);
        _window = new NativeWindow("DeskContainer · 桌面图标", 0x80000000, 0x00080080,
            monitor.WorkArea.ToWin32(), 0, Procedure, AppLog.WindowProcedureFailed);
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
        int cellWidth = Math.Min(area.Width, metrics.Geometry.CellWidth);
        int cellHeight = Math.Min(area.Height, metrics.Geometry.CellHeight);
        int paintHeight = cellHeight + 2 * metrics.Font.LineHeight;
        _frame ??= new GroupBitmap(area.Width, area.Height);
        if (_cellWidth != cellWidth || _cellHeight != cellHeight || _paintHeight != paintHeight)
        {
            _black?.Dispose();
            _white?.Dispose();
            _black = _white = null;
            _cellWidth = cellWidth;
            _cellHeight = cellHeight;
            _paintHeight = paintHeight;
            _horizontalShadow = new byte[cellWidth * paintHeight];
            _labelShadow = new byte[cellWidth * paintHeight];
            _selectionBackgrounds.Clear();
            _paint.Clear();
        }
        if (!ReferenceEquals(_font, metrics.Font))
        {
            _font = metrics.Font;
            _paint.Clear();
        }
        if (_paint.Count != 0)
        {
            var currentNames = cells.Select(cell => cell.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string name in _paint.Keys.Where(name => !currentNames.Contains(name)).ToArray())
                _paint.Remove(name);
        }
        var black = _black ??= new GroupBitmap(cellWidth, paintHeight);
        var white = _white ??= new GroupBitmap(cellWidth, paintHeight);
        var pixels = _frame.Pixels;
        // Alpha-zero pixels would pass both mouse buttons to Explorer.
        pixels.Fill(0x01000000);
        const uint labelFlags = 0xA811; // Center, word break, no prefix, edit control, end ellipsis.
        int Scale(int value) => LayoutScale.ToPixels(value, Monitor.Dpi);
        bool keyboardFocus = _host.HasDesktopFocus;
        foreach (var cell in cells.OrderBy(cell => selection.Contains(cell.Name) &&
            StringComparer.OrdinalIgnoreCase.Equals(cell.Name, selection.Focus)))
        {
            int left = cell.Bounds.Left - area.Left, top = cell.Bounds.Top - area.Top;
            bool selected = selection.Contains(cell.Name);
            bool focused = keyboardFocus && StringComparer.OrdinalIgnoreCase.Equals(cell.Name, selection.Focus);
            bool hovered = _host.IsDesktopHovered(cell.Name);
            bool cut = _host.IsDesktopCut(cell.Name);
            bool expand = selected && focused;
            int renderedHeight = expand ? paintHeight : cellHeight;
            var state = new SelectionState(selected, selected && keyboardFocus, hovered);
            var visual = _host.FindLooseVisual(cell.Name, metrics.Geometry.IconSize);
            if (!_paint.TryGetValue(cell.Name, out var cached) || !ReferenceEquals(cached.Visual, visual) ||
                cached.State != state || cached.Focused != focused || cached.Cut != cut)
            {
                string label = visual?.DisplayName ?? Path.GetFileName(cell.Name);
                int highlightHeight = HighlightHeight(label, expand, renderedHeight);
                var backdrop = selected || hovered ? PaintSelection(state, highlightHeight) : null;
                PaintImage(black, 0, visual, focused && !selected, highlightHeight);
                PaintImage(white, 0xFFFFFF, visual, focused && !selected, highlightHeight);
                Win32.GdiFlush();
                var dark = black.Pixels;
                var light = white.Pixels;
                var composed = cached?.Pixels ?? new uint[cellWidth * paintHeight];
                for (int index = 0; index < composed.Length; index++)
                {
                    uint image = PixelCompositing.Composite(0, dark[index], light[index], 0);
                    if (cut && index / cellWidth < metrics.Geometry.IconSize + Scale(2))
                        image = (image >> 1) & 0x7F7F7F7F;
                    uint background = backdrop is not null && index < backdrop.Length ? backdrop[index] : 0;
                    composed[index] = BlendOver(image, BlendOver(background, 0x01000000));
                }
                PaintLabel(label, composed, renderedHeight);
                _paint[cell.Name] = cached = new(visual, state, focused, cut, composed);
            }
            int xStart = Math.Max(0, left);
            int yStart = Math.Max(0, top);
            int width = Math.Min(area.Width, left + Math.Min(cellWidth, cell.Bounds.Width)) - xStart;
            int bottom = Math.Min(area.Height, top + (expand ? renderedHeight : Math.Min(cellHeight, cell.Bounds.Height)));
            if (width <= 0) continue;
            for (int y = yStart; y < bottom; y++)
            {
                var from = cached.Pixels.AsSpan((y - top) * cellWidth + xStart - left, width);
                var to = pixels.Slice(y * area.Width + xStart, width);
                if (y - top < cellHeight) from.CopyTo(to);
                else
                    for (int x = 0; x < width; x++) to[x] = BlendOver(from[x], to[x]);
            }
        }

        if (marquee is { } box) DrawMarquee(pixels, area, box);
        _ready = Win32.PresentArgbWindow(Handle, _frame.Dc, area.Width, area.Height,
            new Win32.Point(area.Left, area.Top));
        return _ready;

        int HighlightHeight(string label, bool expand, int renderedHeight)
        {
            int minimum = Math.Min(cellHeight, metrics.Geometry.IconSize + Scale(7) + 2 * metrics.Font.LineHeight);
            int margin = Scale(3), top = metrics.Geometry.IconSize + Scale(4);
            if (!expand || cellWidth <= 2 * margin || top >= renderedHeight) return minimum;
            nint dc = black.Dc;
            nint previous = Win32.SelectObject(dc, metrics.Font.DangerousGetHandle());
            try
            {
                var text = new Win32.Rect(margin, top, cellWidth - 2 * margin, renderedHeight - top);
                int height = Win32.DrawText(dc, label, -1, ref text, labelFlags | 0x400); // DT_CALCRECT
                return Math.Clamp(top + height + Scale(3), minimum, renderedHeight);
            }
            finally { if (previous != 0) Win32.SelectObject(dc, previous); }
        }

        uint[] PaintSelection(SelectionState state, int height)
        {
            if (_selectionBackgrounds.TryGetValue((state, height), out var background)) return background;
            _selectionTheme ??= DesktopSelectionTheme.Open(Handle, Monitor.Dpi);
            var bounds = new Win32.Rect(0, 0, cellWidth, height);
            black.Pixels.Clear();
            white.Pixels.Fill(0xFFFFFF);
            _selectionTheme.Draw(black.Dc, in bounds, state.Selected, state.Active, state.Hovered);
            _selectionTheme.Draw(white.Dc, in bounds, state.Selected, state.Active, state.Hovered);
            Win32.GdiFlush();
            background = new uint[cellWidth * height];
            var dark = black.Pixels;
            var light = white.Pixels;
            // The theme paints into GDI surfaces. Recover its transparency for the layered desktop window.
            for (int index = 0; index < background.Length; index++)
                background[index] = PixelCompositing.Composite(0, dark[index], light[index], 0);
            _selectionBackgrounds.Add((state, height), background);
            return background;
        }

        void PaintImage(GroupBitmap bitmap, uint background, DesktopItemVisual? visual, bool focused, int highlightHeight)
        {
            bitmap.Pixels.Fill(background);
            int size = Math.Min(metrics.Geometry.IconSize, Math.Min(cellWidth, cellHeight));
            if (visual is not null)
                Win32.DrawIconEx(bitmap.Dc, (cellWidth - size) / 2, Scale(2), visual.Icon, size, size, 0, 0, 3);
            if (focused && cellWidth > 2 && highlightHeight > 2)
                Win32.DrawFocusRect(bitmap.Dc, new(1, 1, cellWidth - 2, highlightHeight - 2));
        }

        void PaintLabel(string label, Span<uint> composed, int renderedHeight)
        {
            black.Pixels.Clear();
            nint dc = black.Dc;
            Win32.SetBkMode(dc, 1);
            Win32.SetTextColor(dc, 0xFFFFFF);
            nint previous = Win32.SelectObject(dc, metrics.Font.DangerousGetHandle());
            int margin = Scale(3), top = metrics.Geometry.IconSize + Scale(4);
            if (cellWidth > 2 * margin && top < renderedHeight)
            {
                var text = new Win32.Rect(margin, top, cellWidth - 2 * margin,
                    Math.Min(renderedHeight - top, (renderedHeight > cellHeight ? 4 : 2) * metrics.Font.LineHeight));
                Win32.DrawText(dc, label, -1, ref text, labelFlags);
            }
            if (previous != 0) Win32.SelectObject(dc, previous);
            Win32.GdiFlush();

            // Rasterize the font once at the target DPI. The shadow uses a separate alpha
            // mask, so its blur does not soften or recolor the foreground glyphs.
            var glyphs = black.Pixels;
            TextShadowMask.Build(glyphs, _horizontalShadow, _labelShadow, cellWidth, paintHeight, _shadowFalloff);
            int offset = Scale(1) * cellWidth;
            for (int index = Math.Max(0, top - _shadowFalloff.Length) * cellWidth; index < renderedHeight * cellWidth; index++)
            {
                uint glyph = glyphs[index] & 0xFFFFFF;
                int shadow = index >= offset ? _labelShadow[index - offset] * 9 / 10 : 0;
                if (glyph == 0 && shadow == 0) continue;
                uint textPixel = PixelCompositing.Composite(0, glyph, 0xFFFFFF, 0, shadow);
                composed[index] = BlendOver(textPixel, composed[index]);
            }
        }
    }

    private static void DrawMarquee(Span<uint> pixels, LayoutRect area, LayoutRect box)
    {
        for (int y = Math.Max(area.Top, box.Top); y < Math.Min(area.Bottom, box.Bottom); y++)
            for (int x = Math.Max(area.Left, box.Left); x < Math.Min(area.Right, box.Right); x++)
            {
                int index = (y - area.Top) * area.Width + x - area.Left;
                bool edge = x == box.Left || x == box.Right - 1 || y == box.Top || y == box.Bottom - 1;
                uint source = edge ? 0xC05090C0 : 0x30182C30;
                pixels[index] = BlendOver(source, pixels[index]);
            }
    }

    private static uint BlendOver(uint source, uint destination)
    {
        uint remaining = 256 - (source >> 24);
        uint rb = ((destination & 0xFF00FF) * remaining >> 8) & 0xFF00FF;
        uint ag = (((destination >> 8) & 0xFF00FF) * remaining) & 0xFF00FF00;
        return source + rb + ag;
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0015: // WM_SYSCOLORCHANGE
            case 0x001A: // WM_SETTINGCHANGE
            case 0x031A: // WM_THEMECHANGED
                _selectionTheme?.Dispose();
                _selectionTheme = null;
                _selectionBackgrounds.Clear();
                _paint.Clear();
                _host.RequestDesktopRedraw();
                break;
            case 0x0046 when _ready: // WM_WINDOWPOSCHANGING
                // Keep click activation from raising the whole icon layer. Explicit desktop placement uses SWP_NOACTIVATE.
                var position = (WindowPosition*)lp;
                if ((position->Flags & 0x10) == 0) position->Flags |= 0x4; // SWP_NOZORDER
                break;
            case 0x000F:
                Win32.BeginPaint(Handle, out var paint);
                Win32.EndPaint(Handle, in paint);
                return 0;
            case 0x0006:
                _host.DesktopActivationChanged(this, (wp & 0xFFFF) != 0);
                break;
            case 0x0008:
                _host.DesktopActivationChanged(this, false);
                if (Win32.GetCapture() == Handle && Win32.GetAsyncKeyState(1) >= 0) _host.DesktopRelease();
                break;
            case 0x0201 when Win32.GetCursorPos(out var start) != 0:
                _host.DesktopPress(this, start);
                return 0;
            case 0x0200 when Win32.GetCapture() == Handle && Win32.GetCursorPos(out var cursor) != 0:
                _host.DesktopMotion(cursor);
                return 0;
            case 0x0200 when Win32.GetCursorPos(out var hover) != 0:
                if (_rightPress is { } rightStart && !IsRightClick(rightStart, hover)) _rightPress = null;
                if (!_trackingMouse) _trackingMouse = Win32.TrackMouseLeave(Handle);
                _host.DesktopHover(this, hover);
                return 0;
            case 0x02A3:
                _trackingMouse = false;
                _host.DesktopHover(this, null);
                return 0;
            case 0x0202:
                _host.DesktopRelease();
                return 0;
            case 0x0203 when Win32.GetCursorPos(out var open) != 0:
                _host.DesktopDoubleClick(open);
                return 0;
            case 0x0204:
                _rightPress = Win32.GetCursorPos(out var right) != 0 ? right : null;
                return 0;
            case 0x0205:
                var startPoint = _rightPress;
                _rightPress = null;
                if (startPoint is { } down && Win32.GetCursorPos(out var menu) != 0 && IsRightClick(down, menu))
                    _host.DesktopContext(this, menu, keyboard: false);
                return 0;
            case 0x0100 when Win32.GetForegroundWindow() == Handle:
                if (_host.DesktopKey(this, (int)wp)) return 0;
                break;
            case 0x0104 when Win32.GetForegroundWindow() == Handle:
                if (wp == 0x79 && Win32.GetKeyState(0x10) < 0 && _host.DesktopKey(this, (int)wp)) return 0;
                if (_host.DesktopSystemKey((int)wp)) return 0;
                break;
            case 0x001F:
            case 0x0215:
                _host.CancelDesktopGesture(cancelMarquee: true);
                return 0;
        }
        return null;
    }

    private static bool IsRightClick(Win32.Point down, Win32.Point current) =>
        Math.Abs(current.X - down.X) < Win32.GetSystemMetrics(68) &&
        Math.Abs(current.Y - down.Y) < Win32.GetSystemMetrics(69);

    public void Dispose()
    {
        _drop.Dispose();
        _window.Dispose();
        _frame?.Dispose();
        _black?.Dispose();
        _white?.Dispose();
        _selectionTheme?.Dispose();
    }
}
