using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class GroupWindow : IDisposable
{
    private const uint SnapGlowTimer = 2;
    private const uint ResizeFrameIntervalMs = 8;
    private const uint HighlightColor = 0xFFCD60;
    private static readonly long ResizeFrameTicks = Stopwatch.Frequency * ResizeFrameIntervalMs / 1000;
    private readonly IGroupWindowActions _actions;
    private readonly NativeWindow _window;
    private readonly FileDropTarget _dropTarget;
    private readonly GroupItemGrid _grid;
    private IReadOnlyList<string> _visibleMembers;
    private readonly LayeredGroupSurface _surface = new();
    private GroupAppearanceSettings _appearance;
    private int? _previewTransparency;
    private bool _light, _presented;
    private Win32.Rect _beforeDrag;
    private Win32.Point _pointerOrigin;
    private GroupSnap? _groupSnap;
    private EdgeGlowFade _horizontalGlow;
    private EdgeGlowFade _verticalGlow;
    private bool _glowTimerRunning;
    private int _dragHit;
    private bool _captured;
    private bool _resizePending;
    private long _nextResizeFrame;
    private string? _dragItem;
    private bool _itemDragging;
    private GroupItemDragPreview? _dragPreview;
    private GroupWindow? _hoveredGroup;
    private bool _dropHighlight;
    private bool _itemDropHighlight;
    private int _wheelDelta;
    private uint _dpi = 96;
    private uint _startDpi;
    private (int Width, int Height, int Radius) _windowRegion;
    public DesktopGroup Group { get; private set; }
    public nint Handle => _window.Handle;
    public bool IsManipulating => _captured;
    public Win32.Rect Bounds { get { Win32.GetWindowRect(Handle, out var rectangle); return rectangle; } }
    private int Scale(int value) => (int)Math.Round(value * _dpi / 96d);
    private Win32.Rect Client { get { Win32.GetClientRect(Handle, out var rectangle); return rectangle; } }
    public string? SelectedItem => _grid.Selected;
    public Win32.Point MinimumSize => _grid.Layout.MinimumSize(Group.Members.Count, Scale);

    public GroupWindow(IGroupWindowActions actions, nint owner, DesktopGroup group, Win32.Rect bounds,
        GroupAppearanceSettings appearance, bool light)
    {
        _actions = actions;
        _appearance = appearance;
        _light = light;
        Group = group;
        _visibleMembers = actions.VisibleMembers(group);
        _grid = new GroupItemGrid(actions.FindVisual, actions.GetItemGridMetrics(_dpi));
        _window = new NativeWindow(group.Title, 0x80000000, 0x08080080, bounds, owner, Procedure);
        _dpi = Math.Max(96u, Win32.GetDpiForWindow(Handle));
        _grid.Layout = _actions.GetItemGridMetrics(_dpi);
        uint disabledRendering = 1;
        Win32.DwmSetWindowAttribute(Handle, 2, in disabledRendering, sizeof(uint));
        try
        {
            UpdateWindowRegion();
            _dropTarget = new FileDropTarget(Handle, () => _actions.CanEdit, () => !_actions.UseTakeoverLayout && Group.MoveShortcutsOnDrop,
                files => _actions.AddDroppedFiles(Group.Id, files), HighlightDrop);
        }
        catch { _window.Dispose(); throw; }
    }

    public void SetAppearance(GroupAppearanceSettings appearance, bool light)
    {
        _appearance = appearance;
        _light = light;
        UpdateWindowRegion();
        Invalidate();
    }

    public void SetTransparencyPreview(int? transparency)
    {
        if (_previewTransparency == transparency) return;
        _previewTransparency = transparency;
        Invalidate();
    }

    public void SetBounds(Win32.Rect bounds)
    {
        const uint swpNoZOrder = 0x0004, swpNoActivate = 0x0010, swpNoCopyBits = 0x0100;
        var client = Client;
        bool resized = client.Width != bounds.Width || client.Height != bounds.Height;
        uint flags = swpNoZOrder | swpNoActivate;
        if (resized) flags |= swpNoCopyBits;
        if (Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags) != 0 && resized)
            Win32.UpdateWindow(Handle);
    }

    private void UpdateWindowRegion()
    {
        var client = Client;
        if (client.Width <= 0 || client.Height <= 0) return;
        int radius = Scale(_appearance.CornerStyle switch
        {
            GroupCornerStyle.Small => 4,
            GroupCornerStyle.Rounded => 8,
            _ => 0,
        });
        radius = Math.Min(radius, Math.Min(client.Width, client.Height) / 2);
        (int Width, int Height, int Radius) next = radius == 0 ? default : (client.Width, client.Height, radius);
        if (_windowRegion == next) return;
        var previous = _windowRegion;
        _windowRegion = next;
        if (!Win32.SetRoundedWindowRegion(Handle, next.Width, next.Height, next.Radius))
        {
            _windowRegion = previous;
            AppLog.Write("WARN", "无法更新分组窗口的圆角轮廓。");
        }
    }

    public Win32.Point FitGrid(Win32.Rect workArea) => _grid.Fit(_visibleMembers.Count, Client, workArea, Scale);

    public void RefreshMembers()
    {
        _visibleMembers = _actions.VisibleMembers(Group);
        if (_grid.Selected is { } selected && !_visibleMembers.Contains(selected, StringComparer.OrdinalIgnoreCase))
            _grid.Select(null);
        Invalidate();
    }

    public void CancelManipulation() => EndManipulation(true);

    public string? MemberAt(Win32.Point screen)
    {
        Win32.ScreenToClient(Handle, ref screen);
        return ItemAt(screen);
    }

    public void RefreshItemGrid()
    {
        _grid.Layout = _actions.GetItemGridMetrics(_dpi);
        Invalidate();
    }

    public void ResetGrid() { _grid.Reset(); Invalidate(); }

    public void ClearSelection()
    {
        if (SelectedItem is null) return;
        _grid.Select(null);
        Invalidate();
    }

    public bool PlaceAboveDesktop(nint below)
    {
        if (_captured || Win32.IsWindow(below) == 0) return false;
        if (!_presented && !RenderFrame()) return false;
        return PlaceDesktopWindow(Handle, below);
    }

    internal static bool PlaceDesktopWindow(nint window, nint below)
    {
        if (Win32.IsWindow(below) == 0) return false;
        const uint gwHwndPrev = 3;
        const uint swpNoSize = 0x0001, swpNoMove = 0x0002, swpNoZOrder = 0x0004;
        const uint swpNoActivate = 0x0010, swpShowWindow = 0x0040, swpNoOwnerZOrder = 0x0200;
        bool hidden = Win32.IsWindowVisible(window) == 0;
        uint flags = swpNoSize | swpNoMove | swpNoActivate | swpNoOwnerZOrder;
        if (hidden) flags |= swpShowWindow;
        nint previous = Win32.GetWindow(below, gwHwndPrev);
        if (previous == 0)
            return Win32.IsWindow(below) != 0 && Position(0, flags);

        // Some Shell windows reject use as a Z-order anchor. Walk upward to an allowed slot.
        for (int attempt = 0; previous != 0 && attempt < 256; attempt++)
        {
            if (previous == window)
                return !hidden || Position(0, flags | swpNoZOrder);
            if (Position(previous, flags)) return true;
            previous = Win32.GetWindow(previous, gwHwndPrev);
        }
        return false;

        bool Position(nint after, uint placementFlags) =>
            Win32.SetWindowPos(window, after, 0, 0, 0, 0, placementFlags) != 0 &&
            (!hidden || Win32.IsWindowVisible(window) != 0);
    }

    private void HighlightDrop(bool enabled)
    {
        if (_dropHighlight == enabled) return;
        _dropHighlight = enabled;
        Invalidate();
    }

    private void HighlightItemDrop(bool enabled)
    {
        _itemDropHighlight = enabled;
        Invalidate();
    }

    private int HitTest(Win32.Point screen)
    {
        var bounds = Bounds;
        int x = screen.X - bounds.Left, y = screen.Y - bounds.Top;
        int edge = Scale(8);
        if (x < edge) return y < edge ? 13 : y >= bounds.Height - edge ? 16 : 10;
        if (x >= bounds.Width - edge) return y < edge ? 14 : y >= bounds.Height - edge ? 17 : 11;
        if (y < edge) return 12;
        if (y >= bounds.Height - edge) return 15;
        if (y >= Scale(GroupItemGrid.HeaderHeight)) return 0;
        if (x >= bounds.Width - Scale(42)) return 1;
        return 2;
    }

    private void BeginManipulation(Win32.Point client)
    {
        if (_captured) return;
        _pointerOrigin = ToScreen(client);
        _dragHit = HitTest(_pointerOrigin);
        if (_dragHit == 1) { _actions.ShowGroupMenu(this); return; }
        if (_dragHit == 0)
        {
            if (!_grid.TryScrollTo(client, Client, _visibleMembers.Count, Scale))
            {
                _grid.Select(ItemAt(client));
                if (_grid.Selected is { } item && _actions.CanDragItem(this, item))
                {
                    // Full mouse capture outside the window requires a foreground window.
                    Win32.SetForegroundWindow(Handle);
                    _dragItem = item;
                    _captured = true;
                    Win32.SetCapture(Handle);
                    Win32.SetTimer(Handle, 1, 40, 0);
                }
            }
            Invalidate();
            return;
        }
        if (!_actions.CanEdit) return;
        _beforeDrag = Bounds;
        _startDpi = _dpi;
        Win32.SetForegroundWindow(Handle);
        _captured = true;
        Win32.SetCapture(Handle);
        Win32.SetTimer(Handle, 1, _dragHit >= 10 ? ResizeFrameIntervalMs : 40u, 0);
        Invalidate();
    }

    private void ApplyPendingResize()
    {
        if (!_resizePending) return;
        long now = Stopwatch.GetTimestamp();
        if (now < _nextResizeFrame || Win32.GetCursorPos(out var pointer) == 0) return;
        _resizePending = false;
        _nextResizeFrame = now + ResizeFrameTicks;
        UpdateManipulation(pointer);
    }

    private void UpdateManipulation(Win32.Point pointer)
    {
        int dx = pointer.X - _pointerOrigin.X, dy = pointer.Y - _pointerOrigin.Y;
        if (_dragItem is { } item)
        {
            if (!_itemDragging && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
            {
                try { _dragPreview = new GroupItemDragPreview(_actions.FindVisual(item), pointer, _grid.Layout.IconSize); }
                catch { EndManipulation(true); throw; }
                _itemDragging = true;
            }
            _dragPreview?.Move(pointer);
            UpdateItemDragTarget(pointer);
            return;
        }
        var bounds = _beforeDrag;
        if (_groupSnap is null && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
            _groupSnap = _actions.CreateGroupSnap(this);
        if (_dragHit == 2)
        {
            double scale = (double)_dpi / _startDpi;
            int x = pointer.X - (int)Math.Round((_pointerOrigin.X - bounds.Left) * scale);
            int y = pointer.Y - (int)Math.Round((_pointerOrigin.Y - bounds.Top) * scale);
            bounds = new(x, y, (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
            if (_groupSnap is not null) bounds = _groupSnap.Apply(bounds);
        }
        else
        {
            var minimum = MinimumSize;
            int minimumHeight = minimum.Y;
            int minimumWidth = minimum.X;
            GlowSide? horizontal = _dragHit switch
            {
                10 or 13 or 16 => GlowSide.Left,
                11 or 14 or 17 => GlowSide.Right,
                _ => null,
            };
            GlowSide? vertical = _dragHit switch
            {
                12 or 13 or 14 => GlowSide.Top,
                15 or 16 or 17 => GlowSide.Bottom,
                _ => null,
            };
            if (horizontal == GlowSide.Left) bounds.Left = Math.Min(bounds.Left + dx, bounds.Right - minimumWidth);
            if (horizontal == GlowSide.Right) bounds.Right = Math.Max(bounds.Right + dx, bounds.Left + minimumWidth);
            if (vertical == GlowSide.Top) bounds.Top = Math.Min(bounds.Top + dy, bounds.Bottom - minimumHeight);
            if (vertical == GlowSide.Bottom) bounds.Bottom = Math.Max(bounds.Bottom + dy, bounds.Top + minimumHeight);
            if (_groupSnap is not null)
                bounds = _groupSnap.ApplyResize(bounds, horizontal, vertical, minimumWidth, minimumHeight);
        }
        var actualBounds = Bounds;
        if (!actualBounds.Equals(bounds))
        {
            SetBounds(bounds);
            actualBounds = Bounds;
        }
        if (_groupSnap is { GlowEnabled: true } snap)
        {
            var (horizontal, vertical) = snap.GetGlow(actualBounds);
            _actions.UpdateGroupSnapGlow(this, horizontal, vertical);
        }
    }

    private void EndManipulation(bool cancel, Win32.Point? releasePoint = null)
    {
        if (!_captured) return;
        string? item = _dragItem;
        bool dropItem = _itemDragging && !cancel;
        _dragItem = null;
        if (_groupSnap is { GlowEnabled: true }) _actions.UpdateGroupSnapGlow(this, null, null);
        _groupSnap = null;
        _itemDragging = false;
        _dragPreview?.Dispose();
        _dragPreview = null;
        SetHoveredGroup(null);
        _captured = false;
        _resizePending = false;
        _nextResizeFrame = 0;
        Win32.KillTimer(Handle, 1);
        if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        if (item is not null)
        {
            Win32.SetCursor(Win32.LoadCursor(0, 32512));
            if (dropItem && releasePoint is { } point)
                _actions.DropItem(this, item, point);
            return;
        }
        if (cancel) SetBounds(_beforeDrag);
        else if (!Bounds.Equals(_beforeDrag)) _actions.SaveGroupBounds(this);
        Invalidate();
    }

    private void UpdateItemDragTarget(Win32.Point point)
    {
        if (!_itemDragging || _dragItem is not { } item) return;
        var (group, desktop) = _actions.FindItemDropTarget(this, item, point);
        SetHoveredGroup(group);
        Win32.SetCursor(Win32.LoadCursor(0, group is not null || desktop ? 32646 : 32648));
    }

    private void SetHoveredGroup(GroupWindow? group)
    {
        if (_hoveredGroup == group) return;
        _hoveredGroup?.HighlightItemDrop(false);
        _hoveredGroup = group;
        _hoveredGroup?.HighlightItemDrop(true);
    }

    private Win32.Point ToScreen(Win32.Point client)
    {
        Win32.ClientToScreen(Handle, ref client);
        return client;
    }

    private static Win32.Point MousePoint(nint parameter) =>
        new(unchecked((short)parameter), unchecked((short)(parameter >> 16)));

    private string? ItemAt(Win32.Point client) => HitTest(ToScreen(client)) == 0 ?
        _grid.Hit(client, Client, _visibleMembers, Scale) : null;

    public void SetSnapGlow(EdgeGlow? horizontal, EdgeGlow? vertical, long now)
    {
        bool changed = _horizontalGlow.Set(horizontal, now);
        changed |= _verticalGlow.Set(vertical, now);
        if (!changed) return;
        UpdateSnapGlowTimer(now);
        Invalidate();
    }

    private void UpdateSnapGlowTimer(long now)
    {
        bool needsFrames = _horizontalGlow.NeedsFrames(now) || _verticalGlow.NeedsFrames(now);
        if (_glowTimerRunning == needsFrames) return;
        if (needsFrames) _glowTimerRunning = Win32.SetTimer(Handle, SnapGlowTimer, 16, 0) != 0;
        else
        {
            Win32.KillTimer(Handle, SnapGlowTimer);
            _glowTimerRunning = false;
        }
    }

    private void Paint()
    {
        Win32.BeginPaint(Handle, out var paint);
        try { RenderFrame(); }
        finally { Win32.EndPaint(Handle, in paint); }
    }

    private bool RenderFrame()
    {
        var rect = Client;
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        int header = Scale(GroupItemGrid.HeaderHeight);
        int border = Scale(2);
        var inner = new Win32.Rect(border, border, rect.Width - 2 * border, rect.Height - 2 * border);
        int innerRadius = Math.Max(0, _windowRegion.Radius - border);
        bool active = _captured && _dragItem is null && (_dragHit != 2 || _groupSnap?.GlowEnabled == false);
        bool dropHighlight = _dropHighlight || _itemDropHighlight;
        var palette = GroupPalette.ForTheme(_light);
        uint borderColor = active || dropHighlight ? HighlightColor : palette.Border;
        uint headerColor = dropHighlight ? palette.DropHeader : palette.Header;
        _presented = _surface.Render(Handle, rect.Width, rect.Height, _windowRegion.Radius, border,
            GroupAppearanceSettings.ClampBackgroundTransparency(_previewTransparency ?? _appearance.BackgroundTransparency),
            _dpi, _light, DrawBackground, DrawContent);
        return _presented;

        void DrawBackground(nint dc)
        {
            Fill(dc, rect, borderColor);
            Fill(dc, inner, palette.Body, innerRadius);
            Fill(dc, inner, headerColor, innerRadius, header);
            PaintSnapGlow(dc, rect, inner, innerRadius, border, header, borderColor, headerColor, palette.Body);
        }

        void DrawContent(nint dc, bool textMask)
        {
            string text = dropHighlight
                ? (!_actions.UseTakeoverLayout && (_itemDropHighlight || Group.MoveShortcutsOnDrop) ? "松开以移入" : "松开以加入")
                : Group.Title;
            bool showMoveBadge = !dropHighlight && !_actions.UseTakeoverLayout && Group.MoveShortcutsOnDrop;
            int titleRightMargin = showMoveBadge ? 114 : 78;
            uint foreground = textMask ? 0xFFFFFFu : palette.Text;
            DrawLabel(dc, text, new(Scale(12), 0, rect.Width - Scale(titleRightMargin), header), 14, 600, foreground);
            if (showMoveBadge)
                DrawLabel(dc, "移入", new(rect.Width - Scale(104), 0, rect.Width - Scale(62), header), 11, 600, textMask ? foreground : palette.AccentText);
            DrawLabel(dc, _visibleMembers.Count.ToString(), new(rect.Width - Scale(62), 0, rect.Width - Scale(34), header), 11, 400,
                textMask ? foreground : palette.SecondaryText);
            DrawLabel(dc, "···", new(rect.Width - Scale(35), 0, rect.Width - Scale(9), header), 18, 600, foreground);
            if (!textMask) _grid.Paint(dc, rect, _visibleMembers, Scale, _light);
        }
    }

    private void PaintSnapGlow(nint dc, Win32.Rect client, Win32.Rect inner, int innerRadius, int border, int header,
        uint borderColor, uint headerColor, uint bodyColor)
    {
        long now = Environment.TickCount64;
        var horizontal = _horizontalGlow.Sample(now);
        var vertical = _verticalGlow.Sample(now);
        if (horizontal is null && vertical is null) return;

        var bounds = Bounds;
        int depth = Scale(9);
        nint innerRegion = Win32.CreateRoundedClipRegion(dc, inner, innerRadius);
        if (innerRegion == 0) return;
        try
        {
            const int rgnAnd = 1, rgnDiff = 4;
            PaintClippedEdges(rgnAnd, borderOnly: false);
            if (borderColor != HighlightColor) PaintClippedEdges(rgnDiff, borderOnly: true);
        }
        finally { Win32.DeleteObject(innerRegion); }

        void PaintClippedEdges(int mode, bool borderOnly)
        {
            int state = Win32.SaveDc(dc);
            if (state == 0) return;
            try
            {
                if (Win32.ExtSelectClipRgn(dc, innerRegion, mode) <= 1) return;
                if (horizontal is { } x) PaintEdge(x, borderOnly);
                if (vertical is { } y) PaintEdge(y, borderOnly);
            }
            finally { Win32.RestoreDc(dc, state); }
        }

        void PaintEdge(EdgeGlow edge, bool borderOnly)
        {
            bool vertical = edge.Side is GlowSide.Left or GlowSide.Right;
            int length = vertical ? client.Height : client.Width;
            if (length <= 0 || edge.Intensity == 0) return;
            int origin = vertical ? bounds.Top : bounds.Left;
            int overlapStart = Math.Clamp(edge.Start - origin, 0, length);
            int overlapEnd = Math.Clamp(edge.End - origin, 0, length);
            int taper = Math.Max(1, Math.Min(Scale(16) + _windowRegion.Radius, length / 2));
            int tail = Math.Max(Scale(30), Math.Max(overlapStart, length - overlapEnd));
            int corner = Math.Min(border + innerRadius, length / 2);
            Span<int> stops = stackalloc int[]
            {
                0, length, taper / 2, taper, length - taper, length - taper / 2,
                overlapStart / 2, overlapStart, overlapEnd, (overlapEnd + length) / 2,
                corner, length - corner,
                vertical ? Math.Min(header, length) : 0,
            };
            stops.Sort();

            int firstOffset = borderOnly ? 0 : border;
            int endOffset = borderOnly ? Math.Min(depth, border + innerRadius) : depth;
            for (int offset = firstOffset; offset < endOffset; offset++)
            {
                double falloff = 1d - (double)offset / depth;
                double opacity = edge.Intensity * 0.009 * falloff * falloff;
                for (int segment = 1; segment < stops.Length; segment++)
                {
                    int start = stops[segment - 1], end = stops[segment];
                    if (start == end || (borderOnly && offset >= border && start >= corner && end <= length - corner))
                        continue;
                    var strip = edge.Side switch
                    {
                        GlowSide.Left => new Win32.Rect(offset, start, 1, end - start),
                        GlowSide.Right => new Win32.Rect(client.Width - 1 - offset, start, 1, end - start),
                        GlowSide.Top => new Win32.Rect(start, offset, end - start, 1),
                        _ => new Win32.Rect(start, client.Height - 1 - offset, end - start, 1),
                    };
                    uint background = borderOnly ? borderColor : strip.Top < header ? headerColor : bodyColor;
                    Win32.FillGradientRect(dc, strip, GlowColor(background, opacity * Strength(start)),
                        GlowColor(background, opacity * Strength(end)), vertical);
                }
            }

            double Strength(int position)
            {
                int separation = Math.Max(0, Math.Max(overlapStart - position, position - overlapEnd));
                double proximity = 1 - (double)separation / tail;
                double endFade = Math.Min(1, (double)Math.Min(position, length - position) / taper);
                return (0.18 + 0.82 * proximity * proximity * (3 - 2 * proximity)) * endFade * endFade * (3 - 2 * endFade);
            }
        }
    }

    private static uint GlowColor(uint background, double opacity)
    {
        uint Mix(int shift)
        {
            uint from = (background >> shift) & 0xFF;
            uint to = (HighlightColor >> shift) & 0xFF;
            return (uint)Math.Round(from * (1 - opacity) + to * opacity) << shift;
        }
        return Mix(0) | Mix(8) | Mix(16);
    }

    private static void Fill(nint dc, Win32.Rect rect, uint color, int radius = 0, int? bottomClip = null)
    {
        nint brush = Win32.CreateSolidBrush(color);
        try
        {
            if (radius > 0)
            {
                Win32.FillRoundedRect(dc, rect, radius, brush, bottomClip);
            }
            else
            {
                if (bottomClip is { } bottom) rect.Bottom = Math.Min(rect.Bottom, bottom);
                Win32.FillRect(dc, in rect, brush);
            }
        }
        finally { Win32.DeleteObject(brush); }
    }

    private void DrawLabel(nint dc, string text, Win32.Rect bounds, int size, int weight, uint color)
    {
        nint font = Win32.CreateFont(-Scale(size), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI Variable Text");
        nint previous = Win32.SelectObject(dc, font);
        try
        {
            Win32.SetBkMode(dc, 1);
            Win32.SetTextColor(dc, color);
            Win32.DrawText(dc, text, -1, ref bounds, 0x8824);
        }
        finally { Win32.SelectObject(dc, previous); Win32.DeleteObject(font); }
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x000F: Paint(); return 0;
            case 0x0014: return 1;
            case 0x0083:
            case 0x0085: return 0;
            case 0x0086: return 1;
            case 0x0084: return 1;
            case 0x0201: BeginManipulation(MousePoint(lp)); return 0;
            case 0x0200:
                if (!_captured) return 0;
                if (_dragHit < 10) UpdateManipulation(ToScreen(MousePoint(lp)));
                else
                {
                    _resizePending = true;
                    ApplyPendingResize();
                }
                return 0;
            case 0x0202:
                if (_captured)
                {
                    var releasePoint = ToScreen(MousePoint(lp));
                    UpdateManipulation(releasePoint);
                    EndManipulation(false, releasePoint);
                }
                return 0;
            case 0x0203:
                EndManipulation(true);
                if (ItemAt(MousePoint(lp)) is { } name) _actions.OpenItem(name);
                return 0;
            case 0x020A:
                _wheelDelta += unchecked((short)(wp >> 16));
                _grid.Scroll(-(_wheelDelta / 120), Client, _visibleMembers.Count, Scale);
                _wheelDelta %= 120;
                Invalidate();
                return 0;
            case 0x0215: if (_captured && Win32.GetCapture() != Handle) EndManipulation(true); return 0;
            case 0x001F: EndManipulation(true); return 0;
            case 0x0100 when wp == 0x1B && _captured: EndManipulation(true); return 0;
            case 0x0113 when wp == SnapGlowTimer:
                long now = Environment.TickCount64;
                _horizontalGlow.Sample(now);
                _verticalGlow.Sample(now);
                UpdateSnapGlowTimer(now);
                Invalidate();
                return 0;
            case 0x0113:
                if (Win32.GetAsyncKeyState(0x1B) < 0 || Win32.GetAsyncKeyState(0x02) < 0)
                    EndManipulation(true);
                else ApplyPendingResize();
                return 0;
            case 0x0020:
                Win32.GetCursorPos(out var pointer);
                if (_dragItem is not null) { UpdateItemDragTarget(pointer); return 1; }
                int hit = _captured && _dragHit >= 10 ? _dragHit : HitTest(pointer);
                int cursor = hit switch { 10 or 11 => 32644, 12 or 15 => 32645, 13 or 17 => 32642, 14 or 16 => 32643, _ => 32512 };
                Win32.SetCursor(Win32.LoadCursor(0, cursor));
                return 1;
            case 0x0005: UpdateWindowRegion(); Invalidate(); return 0;
            case 0x02E0:
                _dpi = Math.Max(96u, (uint)(wp & 0xFFFF));
                _grid.Layout = _actions.GetItemGridMetrics(_dpi);
                if (_dragItem is not null) { UpdateWindowRegion(); Invalidate(); return 0; }
                if (!_captured) SetBounds(*(Win32.Rect*)lp);
                else if (_dragHit == 2)
                {
                    Win32.GetCursorPos(out var currentPointer);
                    UpdateManipulation(currentPointer);
                }
                UpdateWindowRegion();
                Invalidate();
                return 0;
            case 0x0205:
                if (_captured) { EndManipulation(true); return 0; }
                var cursorPoint = MousePoint(lp);
                if (ItemAt(cursorPoint) is { } item)
                {
                    _grid.Select(item);
                    Invalidate();
                    _actions.ShowItemMenu(this, item, ToScreen(cursorPoint));
                }
                else _actions.ShowGroupMenu(this);
                return 0;
            case 0x007B: return 0;
            case 0x0021: return 3;
            case 0x0010: return 0;
        }
        return null;
    }

    public void Invalidate() => Win32.InvalidateRect(Handle, 0, 0);
    public void UpdateGroup(DesktopGroup group)
    {
        if (Group.Title != group.Title) Win32.SetWindowText(Handle, group.Title);
        Group = group;
        UpdateWindowRegion();
        RefreshMembers();
    }
    public void Dispose()
    {
        EndManipulation(true);
        Win32.KillTimer(Handle, 1);
        Win32.KillTimer(Handle, SnapGlowTimer);
        _dropTarget.Dispose();
        _window.Dispose();
        _surface.Dispose();
    }
}
