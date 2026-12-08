using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockWindow
{
    private Win32.Rect _plate;

    private bool Layout(double elapsed)
    {
        int count = _tiles.Count;
        int padding = Scale(14);
        int gap = Scale(8);
        _width = Math.Max(1, Math.Min(_workArea.Width, Math.Max(Scale(300), count * Scale(58) + Scale(244))));
        _height = Math.Max(1, Math.Min(Scale(_fan.Count > 0 ? 350 : 145), _anchor - _workArea.Top));
        _origin = new(_workArea.Left + (_workArea.Width - _width) / 2, _anchor - _height);
        _iconSize = Math.Min(Scale(48), Math.Max(1,
            (_width - Math.Min(_width / 3, Scale(120))) / Math.Max(1, count) - gap));
        _slot = _iconSize + gap;
        double center = _width / 2d;
        double baseLeft = center - (count - 1) * _slot / 2d;
        int bottom = _height - Scale(7);
        bool active = Animate(_slide, _hidden ? HiddenOffset : 0, elapsed, 25);
        bottom += (int)Math.Round(_slide.Value);

        Span<double> sizes = stackalloc double[count];
        double rowWidth = 0;
        bool magnify = _animate && _pointerOnDock && _press is null && _dragVisual is null && !_hidden && _folder is null;
        for (int i = 0; i < count; i++)
        {
            double distance = Math.Abs(baseLeft + i * _slot - _hoverX);
            double weight = magnify && distance < _slot * 2.05
                ? (1 + Math.Cos(Math.PI * distance / (_slot * 2.05))) / 2
                : 0;
            double room = Math.Max(0, _width - count * _slot - 2 * padding);
            double maximum = Math.Min(_iconSize * 0.58, room / 3);
            sizes[i] = Math.Max(1, _iconSize + maximum * weight);
            rowWidth += sizes[i] + gap;
        }
        rowWidth = Math.Max(0, rowWidth - gap);

        double plateWidth = Math.Min(_width, Math.Max(Scale(170), rowWidth + padding * 2));
        if (_plateWidth.Value == 0 || _resetLayout) _plateWidth.Reset(plateWidth);
        active |= Animate(_plateWidth, plateWidth, elapsed, 28);
        int plateHeight = Scale(62);
        int drawnWidth = Math.Max(1, (int)Math.Round(_plateWidth.Value));
        _plate = new((_width - drawnWidth) / 2, bottom - plateHeight, drawnWidth, plateHeight);

        double position = center - rowWidth / 2;
        for (int i = 0; i < count; i++)
        {
            var tile = _tiles[i];
            double x = position + sizes[i] / 2;
            position += sizes[i] + gap;
            if (!tile.Ready || _resetLayout)
            {
                tile.Center.Reset(x);
                tile.Size.Reset(_iconSize);
                tile.Ready = true;
            }
            bool pressed = _press?.Tile == tile && _dragVisual is null;
            double pressScale = pressed ? 0.97 : 1;
            active |= Animate(tile.Center, x, elapsed, 30);
            active |= Animate(tile.Size, sizes[i] * pressScale, elapsed, pressed ? 32 : 40);
            active |= Animate(tile.Lift, 0, elapsed, 27, 0.72);
            int size = Math.Max(1, (int)Math.Round(tile.Size.Value));
            int lift = (int)Math.Round(Math.Max(-Scale(2), tile.Lift.Value));
            int left = (int)Math.Round(tile.Center.Value - size / 2d);
            tile.Bounds = new(left, bottom - Scale(7) - size - lift, size, size);
        }

        _resetLayout = false;
        active |= LayoutFan(elapsed);
        active |= PlaceDragVisual(elapsed);
        return active;
    }

    private void Draw()
    {
        _canvas.Begin(_width, _height);
        int radius = PlateRadius;
        if (!_highContrast)
        {
            var shadow = new Win32.Rect(_plate.Left, _plate.Top + Scale(3), _plate.Width, _plate.Height);
            _canvas.Shadow(shadow, radius, Scale(9));
        }

        uint rim = _dropHover ? 0xc578abffu : _light ? 0x54ffffffu : 0x369ca9c3u;
        uint lowerRim = _dropHover ? 0x8878abffu : _light ? 0x40717d94u : 0x50222733u;
        uint fill = _light ? 0xffe1e8f4 : 0xff262b37;
        if (_transparent) fill = _light ? 0xaeeef3ff : 0xc0262a35;
        if (_highContrast)
        {
            fill = DockPlatform.SystemColor(5); // COLOR_WINDOW
            rim = lowerRim = DockPlatform.SystemColor(8); // COLOR_WINDOWTEXT
        }
        _canvas.RoundRect(_plate, radius, fill, rim, lowerRim, Math.Max(1, Scale(1)));

        foreach (var tile in _tiles)
        {
            if (_dragVisual?.Tile == tile) continue;
            var icon = _assets.Find(tile.Item);
            if (icon is not null) _canvas.Icon(icon, tile.Bounds);
            else _canvas.Text(DockAssets.GetName(tile.Item), tile.Bounds, Scale(10), TextColor);
        }
        if (_tiles.Count == 0) _canvas.Text("拖入项目以固定", _plate, Scale(13), TextColor);
        DrawFan();
        if (_label is { } label && _folder is null && _dragVisual is null && !_hidden) DrawLabel(label);

        if (!_canvas.Present(Handle, _origin))
        {
            AppLog.Write("WARN", "无法显示 Dock 渲染表面。");
            return;
        }
        if (!_shown)
        {
            Win32.ShowWindow(Handle, 4);
            _shown = true;
        }
        DrawBackdrop();
    }

    private uint TextColor => _highContrast ? DockPlatform.SystemColor(8) : _light ? 0xff17243a : 0xfff2f5fc;
    private uint CardColor => _highContrast ? DockPlatform.SystemColor(5) : _light ? 0xfff3f6fc : 0xff303644;

    private void DrawLabel(DockTile tile)
    {
        string title = _assets.Find(tile.Item)?.DisplayName ?? DockAssets.GetName(tile.Item);
        if (string.IsNullOrWhiteSpace(title)) return;
        int maxWidth = Math.Min(_width, Scale(230));
        int width = Math.Clamp(Scale(title.Length * 8 + 24), Math.Min(maxWidth, Scale(66)), maxWidth);
        int x = Math.Clamp(tile.Bounds.Left + (tile.Bounds.Width - width) / 2, 0, _width - width);
        int y = tile.Bounds.Top - Scale(37);
        var rect = new Win32.Rect(x, y, width, Scale(27));
        _canvas.RoundRect(rect, Scale(9), CardColor);
        _canvas.Text(title, rect, Scale(12), TextColor);
    }

    private void DrawBackdrop()
    {
        if (_glassWindow is not { } window || _glass is not { } glass) return;
        int height = Math.Min(_plate.Bottom, _height) - _plate.Top;
        if (!_transparent || height < Scale(6))
        {
            if (_glassBounds.Width > 0) Win32.ShowWindow(window.Handle, 0);
            _glassBounds = default;
            return;
        }
        var bounds = new Win32.Rect(_origin.X + _plate.Left, _origin.Y + _plate.Top, _plate.Width, height);
        if (bounds.Equals(_glassBounds)) return;
        if (bounds.Width != _glassBounds.Width || bounds.Height != _glassBounds.Height)
        {
            glass.Resize(bounds.Width, _plate.Height, PlateRadius);
            // Keep the Win32 hit region outside the Composition clip's antialiased pixels.
            Win32.SetRoundedWindowRegion(window.Handle, bounds.Width, bounds.Height,
                Math.Min(Math.Max(0, PlateRadius - Scale(4)), bounds.Height / 2));
        }
        Win32.SetWindowPos(window.Handle, Handle, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x50);
        _glassBounds = bounds;
    }

    private int PlateRadius => Math.Min(Scale(23), Math.Min(_plate.Width, _plate.Height) / 2);
}
