using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow : IDisposable
{
    private const uint SnapGlowTimer = 2;
    private const uint ResizeFrameIntervalMs = 8;
    private const uint HighlightColor = 0xFFCD60;
    private const int SwapMouseButtonsMetric = 23;
    private static readonly long ResizeFrameTicks = Stopwatch.Frequency * ResizeFrameIntervalMs / 1000;
    private readonly IGroupWindowActions _actions;
    private readonly NativeWindow _window;
    private readonly FileDropTarget _dropTarget;
    private readonly GroupItemGrid _grid;
    private IReadOnlyList<string> _visibleMembers;
    private readonly LayeredGroupSurface _surface = new();
    private GroupAppearanceSettings _appearance;
    private int? _previewTransparency;
    private bool _light, _presented, _presentingBounds;
    private Win32.Rect _beforeDrag;
    private Win32.Point _pointerOrigin;
    private GroupSnap? _groupSnap;
    private EdgeGlowFade _horizontalGlow;
    private EdgeGlowFade _verticalGlow;
    private bool _glowTimerRunning;
    private int _dragHit;
    private bool _captured;
    private bool _titleMenuPressed;
    private Win32.Point _lastDragPointer;
    private int _dragButton;
    private bool _resizePending;
    private bool MovingWindow => _dragHit is 2 or MoveGripHit;
    private long _nextResizeFrame;
    private string? _dragItem;
    private bool _itemDragging;
    private GroupItemDragPreview? _dragPreview;
    private string? _itemMenuPressed;
    private string? _insertBefore;
    private GroupWindow? _hoveredGroup;
    private bool _dropHighlight;
    private bool _itemDropHighlight;
    private int _wheelDelta;
    private uint _dpi = 96;
    private uint _startDpi;
    private GroupWindowLayout _layout;
    public DesktopGroup Group => _layout.Active;
    public DesktopGroup Anchor => _layout.Anchor;
    public IReadOnlyList<DesktopGroup> Tabs => _layout.Tabs;
    public nint Handle => _window.Handle;
    public bool IsManipulating => _captured;
    public Win32.Rect Bounds { get { Win32.GetWindowRect(Handle, out var rectangle); return rectangle; } }
    private int Scale(int value) => (int)Math.Round(value * _dpi / 96d);
    private Win32.Rect Client { get { Win32.GetClientRect(Handle, out var rectangle); return rectangle; } }
    public string? SelectedItem => _grid.Selected;
    public Win32.Point MinimumSize => _grid.Layout.Geometry.MinimumSize(
        Tabs.Any(tab => DesktopTakeoverLayout.ReferenceMembers(tab).Any()) ? 1 : 0, Scale).ToWin32();

    public GroupWindow(IGroupWindowActions actions, nint owner, GroupWindowLayout layout, Win32.Rect bounds,
        GroupAppearanceSettings appearance, bool light)
    {
        _actions = actions;
        _appearance = appearance;
        _light = light;
        _layout = layout;
        _visibleMembers = actions.VisibleMembers(Group);
        _grid = new GroupItemGrid(actions.FindVisual, actions.GetItemGridMetrics(_dpi));
        _window = new NativeWindow(Group.Title, 0x80000000, 0x08080080, bounds, owner, Procedure, AppLog.WindowProcedureFailed);
        _dpi = Math.Max(96u, Win32.GetDpiForWindow(Handle));
        _grid.Layout = _actions.GetItemGridMetrics(_dpi);
        EnsureActiveTabVisible(bounds.Width);
        uint disabledRendering = 1;
        Win32.DwmSetWindowAttribute(Handle, 2, in disabledRendering, sizeof(uint));
        try
        {
            _dropTarget = new FileDropTarget(Handle, () => _actions.CanEdit,
                files => _actions.AddDroppedFiles(Group.Id, files), HighlightDrop,
                DropEffectPolicy.Effect, AppLog.DropFailed, _actions.DesktopDropEffect,
                (data, point) => _actions.AcceptGroupDrop(data, this, point), _actions.CanAcceptGroupFiles, PreviewInsertion);
        }
        catch { _window.Dispose(); throw; }
    }

    public void SetAppearance(GroupAppearanceSettings appearance, bool light)
    {
        _appearance = appearance;
        _light = light;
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
        var current = Bounds;
        if (current.Equals(bounds)) return;
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        if (current.Width == bounds.Width && current.Height == bounds.Height)
        {
            Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top, 0, 0, noSize | noZOrder | noActivate);
            return;
        }
        // Submit the new position, size and pixels together. Moving first briefly shifts the old frame.
        _presentingBounds = true;
        try { RenderFrame(bounds); }
        finally { _presentingBounds = false; }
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
        return _window.PlaceAbove(below);
    }

    private void HighlightDrop(bool enabled)
    {
        if (_dropHighlight == enabled) return;
        _dropHighlight = enabled;
        Invalidate();
    }

    private void PreviewInsertion(Win32.Point? point)
    {
        string? before = point is { } screen ? MemberAt(screen) : null;
        if (string.Equals(_insertBefore, before, StringComparison.OrdinalIgnoreCase)) return;
        _insertBefore = before;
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
        if (y >= Scale(GroupGridLayout.HeaderHeight)) return 0;
        return TabHeaderHit(x, bounds.Width);
    }

    private void BeginManipulation(Win32.Point client)
    {
        if (_captured) return;
        _pointerOrigin = ToScreen(client);
        _dragHit = HitTest(_pointerOrigin);
        if (HandleTabHeaderPress(client)) return;
        if (_dragHit == 0)
        {
            if (!_grid.TryScrollTo(client, Client, _visibleMembers.Count, Scale))
            {
                _grid.Select(ItemAt(client));
                if (_grid.Selected is { } item && _actions.CanEdit)
                {
                    _dragItem = item;
                    CaptureDrag();
                }
            }
            Invalidate();
            return;
        }
        if (!_actions.CanEdit) return;
        _beforeDrag = Bounds;
        _startDpi = _dpi;
        CaptureDrag();
        Invalidate();
    }

    private void CaptureDrag()
    {
        _captured = true;
        _lastDragPointer = _pointerOrigin;
        _dragButton = Win32.GetSystemMetrics(SwapMouseButtonsMetric) == 0 ? 0x01 : 0x02;
        Win32.SetCapture(Handle);
        // A background window only captures inside its visible area. Poll outside it without raising it.
        Win32.SetTimer(Handle, 1, _dragHit >= 10 ? ResizeFrameIntervalMs : 16u, 0);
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
        _lastDragPointer = pointer;
        int dx = pointer.X - _pointerOrigin.X, dy = pointer.Y - _pointerOrigin.Y;
        if (_pressedTab is not null)
        {
            UpdateTabDrag(pointer, dx, dy);
            return;
        }
        if (_dragItem is { } item)
        {
            if (!_itemDragging && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
            {
                if (_actions.UseDesktopOleDrag)
                {
                    EndManipulation(true);
                    _actions.DragGroupItem(item);
                    return;
                }
                try { _dragPreview = new GroupItemDragPreview(_actions.FindVisual(item), pointer, _grid.Layout.Geometry.IconSize); }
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
        if (MovingWindow)
        {
            double scale = (double)_dpi / _startDpi;
            bounds = GroupPlacement.DragBounds(bounds.ToLayout(), _pointerOrigin.ToLayout(), pointer.ToLayout(), scale).ToWin32();
            SetMergeTarget(_groupSnap is null ? null : _actions.FindWindowMergeTarget(this, bounds));
            if (_groupSnap is not null && _mergeTarget is null) bounds = _groupSnap.Apply(bounds.ToLayout()).ToWin32();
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
            bounds = GroupPlacement.ResizeBounds(bounds.ToLayout(), new(dx, dy), minimum.ToLayout(),
                horizontal, vertical).ToWin32();
            if (_groupSnap is not null)
                bounds = _groupSnap.ApplyResize(bounds.ToLayout(), horizontal, vertical, minimumWidth, minimumHeight).ToWin32();
        }
        var actualBounds = Bounds;
        if (!actualBounds.Equals(bounds))
        {
            SetBounds(bounds);
            actualBounds = Bounds;
        }
        if (_groupSnap is { GlowEnabled: true } snap)
        {
            var (horizontal, vertical) = _mergeTarget is null ? snap.GetGlow(actualBounds.ToLayout()) : default;
            _actions.UpdateGroupSnapGlow(this, horizontal, vertical);
        }
    }

    private void EndManipulation(bool cancel, Win32.Point? releasePoint = null)
    {
        if (!_captured) return;
        string? item = _dragItem;
        bool dropItem = _itemDragging && !cancel;
        var pressedTab = _pressedTab;
        bool tabDragged = pressedTab is not null && _dragPreview is not null;
        GroupWindow? mergeTarget = _mergeTarget;
        _pressedTab = null;
        _tabReorderTarget = null;
        _dragItem = null;
        if (_groupSnap is { GlowEnabled: true }) _actions.UpdateGroupSnapGlow(this, null, null);
        _groupSnap = null;
        _itemDragging = false;
        _dragPreview?.Dispose();
        _dragPreview = null;
        SetHoveredGroup(null);
        SetMergeTarget(null);
        _captured = false;
        _resizePending = false;
        _nextResizeFrame = 0;
        Win32.KillTimer(Handle, 1);
        if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        if (pressedTab is { } tabId)
        {
            Invalidate();
            if (!cancel && releasePoint is { } point)
            {
                if (tabDragged) _actions.DropTab(this, tabId, point, DetachedBounds(point));
                else _actions.SelectTab(this, tabId);
            }
            return;
        }
        if (item is not null)
        {
            Win32.SetCursor(Win32.LoadCursor(0, 32512));
            if (dropItem && releasePoint is { } point)
                _actions.DropItem(this, item, point);
            return;
        }
        if (!cancel && mergeTarget is not null)
        {
            SetBounds(_beforeDrag);
            _actions.MergeGroups(this, mergeTarget);
            return;
        }
        if (cancel) SetBounds(_beforeDrag);
        else if (!Bounds.Equals(_beforeDrag)) _actions.SaveGroupBounds(this);
        Invalidate();
    }

    private void UpdateItemDragTarget(Win32.Point point)
    {
        if (!_itemDragging || _dragItem is null) return;
        var (group, desktop) = _actions.FindItemDropTarget(point);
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

    private bool RenderFrame(Win32.Rect? placement = null)
    {
        var bounds = placement ?? Bounds;
        var rect = placement.HasValue ? new Win32.Rect(0, 0, bounds.Width, bounds.Height) : Client;
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        int header = Scale(GroupGridLayout.HeaderHeight);
        int border = Scale(2);
        int radius = Math.Min(Scale(GroupAppearanceSettings.GetCornerRadiusDip(_appearance.CornerStyle)),
            Math.Min(rect.Width, rect.Height) / 2);
        var inner = new Win32.Rect(border, border, rect.Width - 2 * border, rect.Height - 2 * border);
        int innerRadius = Math.Max(0, radius - border);
        bool active = _captured && _dragItem is null && (!MovingWindow || _groupSnap?.GlowEnabled == false);
        bool merging = _mergeTarget is not null || _mergeHighlight;
        bool dropHighlight = _dropHighlight || _itemDropHighlight || merging;
        var palette = GroupPalette.ForTheme(_light);
        uint borderColor = active || dropHighlight ? HighlightColor : palette.Border;
        uint headerColor = dropHighlight ? palette.DropHeader : palette.Header;
        using var selectionTheme = _grid.Selected is null ? null : DesktopSelectionTheme.Open(Handle, _dpi);
        _presented = _surface.Render(Handle, rect.Width, rect.Height, radius, border, header,
            GroupAppearanceSettings.ClampBackgroundTransparency(_previewTransparency ?? _appearance.BackgroundTransparency),
            _dpi, _light, DrawBackground, DrawContent, placement.HasValue ? new Win32.Point(bounds.Left, bounds.Top) : null);
        return _presented;

        void DrawBackground(nint dc)
        {
            Fill(dc, rect, borderColor);
            Fill(dc, inner, palette.Body, innerRadius);
            Fill(dc, inner, headerColor, innerRadius, header);
            PaintSnapGlow(dc, bounds, rect, inner, radius, innerRadius, border, header, borderColor, headerColor, palette.Body);
        }

        void DrawContent(nint dc, bool textMask)
        {
            uint foreground = textMask ? 0xFFFFFFu : palette.Text;
            if (Tabs.Count > 1 && !dropHighlight) DrawTabs(dc, rect.Width, header, palette, textMask);
            else
            {
                string text = merging ? "松开以合并" : dropHighlight ? "松开以加入" : Group.Title;
                DrawLabel(dc, text, new(Scale(12), 0, rect.Width - Scale(24), header), 14, 600, foreground);
            }
            if (!textMask) _grid.Paint(dc, rect, _visibleMembers, Scale, selectionTheme, _insertBefore);
        }
    }

    private void PaintSnapGlow(nint dc, Win32.Rect bounds, Win32.Rect client, Win32.Rect inner, int radius, int innerRadius, int border, int header,
        uint borderColor, uint headerColor, uint bodyColor)
    {
        long now = Environment.TickCount64;
        var horizontal = _horizontalGlow.Sample(now);
        var vertical = _verticalGlow.Sample(now);
        if (horizontal is null && vertical is null) return;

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
            int taper = Math.Max(1, Math.Min(Scale(16) + radius, length / 2));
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
                var doubleClick = MousePoint(lp);
                var screen = ToScreen(doubleClick);
                if (TabAtScreen(screen) is { } tab)
                    _actions.RenameGroup(tab, TabScreenBounds(tab));
                else if (HitTest(screen) == 2)
                {
                    var origin = ToScreen(new(0, 0));
                    _actions.RenameGroup(Group.Id, new(origin.X, origin.Y, Client.Width, Scale(GroupGridLayout.HeaderHeight)));
                }
                else if (ItemAt(doubleClick) is { } name) _actions.OpenItem(name);
                return 0;
            case 0x020A:
                _wheelDelta += unchecked((short)(wp >> 16));
                int rows = -(_wheelDelta / 120);
                if (Tabs.Count > 1 && IsMergeHeader(MousePoint(lp))) ScrollTabs(rows);
                else _grid.Scroll(rows, Client, _visibleMembers.Count, Scale);
                _wheelDelta %= 120;
                Invalidate();
                return 0;
            case 0x0215: if (_captured && Win32.GetCapture() != Handle) EndManipulation(true); return 0;
            case 0x001F: _titleMenuPressed = false; EndManipulation(true); return 0;
            case 0x0100 when wp == 0x1B && _captured: EndManipulation(true); return 0;
            case 0x0113 when wp == SnapGlowTimer:
                long now = Environment.TickCount64;
                _horizontalGlow.Sample(now);
                _verticalGlow.Sample(now);
                UpdateSnapGlowTimer(now);
                Invalidate();
                return 0;
            case 0x0113:
                if (!_captured) return 0;
                int secondaryButton = _dragButton == 0x01 ? 0x02 : 0x01;
                if (Win32.GetAsyncKeyState(0x1B) < 0 || Win32.GetAsyncKeyState(secondaryButton) < 0)
                    EndManipulation(true);
                else if (Win32.GetCursorPos(out var dragPointer) != 0)
                {
                    if (Win32.GetAsyncKeyState(_dragButton) >= 0)
                    {
                        UpdateManipulation(dragPointer);
                        EndManipulation(false, dragPointer);
                    }
                    else if (_dragHit < 10)
                    {
                        if (!dragPointer.Equals(_lastDragPointer)) UpdateManipulation(dragPointer);
                    }
                    else
                    {
                        _resizePending |= !dragPointer.Equals(_lastDragPointer);
                        ApplyPendingResize();
                    }
                }
                return 0;
            case 0x0020:
                Win32.GetCursorPos(out var pointer);
                if (_dragItem is not null) { UpdateItemDragTarget(pointer); return 1; }
                int hit = _captured ? _dragHit : HitTest(pointer);
                int cursor = hit switch
                {
                    MoveGripHit => 32646, // IDC_SIZEALL
                    10 or 11 => 32644,
                    12 or 15 => 32645,
                    13 or 17 => 32642,
                    14 or 16 => 32643,
                    _ => 32512,
                };
                Win32.SetCursor(Win32.LoadCursor(0, cursor));
                return 1;
            case 0x0005: if (!_presentingBounds) Invalidate(); return 0;
            case 0x031A:
            case 0x0015: Invalidate(); return 0;
            case 0x02E0:
                _dpi = Math.Max(96u, (uint)(wp & 0xFFFF));
                _grid.Layout = _actions.GetItemGridMetrics(_dpi);
                if (_dragItem is not null || _pressedTab is not null || _presentingBounds) { Invalidate(); return 0; }
                if (!_captured) SetBounds(*(Win32.Rect*)lp);
                else if (MovingWindow)
                {
                    Win32.GetCursorPos(out var currentPointer);
                    UpdateManipulation(currentPointer);
                }
                Invalidate();
                return 0;
            case 0x0204:
                _titleMenuPressed = !_captured && IsTitleBar(MousePoint(lp));
                _itemMenuPressed = !_captured && !_titleMenuPressed && Win32.GetCursorPos(out var contextStart) != 0
                    ? MemberAt(contextStart) : null;
                return 0;
            case 0x0205:
                bool showMenu = _titleMenuPressed && IsTitleBar(MousePoint(lp));
                _titleMenuPressed = false;
                if (_captured) { EndManipulation(true); return 0; }
                string? contextItem = _itemMenuPressed;
                _itemMenuPressed = null;
                if (showMenu) _actions.ShowGroupMenu(this);
                else if (contextItem is not null && Win32.GetCursorPos(out var contextEnd) != 0 &&
                    string.Equals(contextItem, MemberAt(contextEnd), StringComparison.OrdinalIgnoreCase))
                {
                    _grid.Select(contextItem);
                    Invalidate();
                    _actions.ShowGroupItemMenu(contextItem, contextEnd);
                }
                return 0;
            case 0x007B: return 0;
            case 0x0021: return 3;
            case 0x0010: return 0;
        }
        return null;
    }

    private bool IsTitleBar(Win32.Point client) => client.X >= 0 && client.X < Client.Width &&
        client.Y >= 0 && client.Y < Scale(GroupGridLayout.HeaderHeight);

    public void Invalidate() => Win32.InvalidateRect(Handle, 0, 0);
    public void UpdateLayout(GroupWindowLayout layout)
    {
        bool changedTab = Group.Id != layout.Active.Id;
        if (Group.Title != layout.Active.Title) Win32.SetWindowText(Handle, layout.Active.Title);
        _layout = layout;
        if (changedTab)
        {
            _grid.Select(null);
            _grid.Reset();
        }
        EnsureActiveTabVisible(Client.Width);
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
