using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class GroupWindow : IDisposable
{
    private readonly IGroupWindowActions _actions;
    private readonly NativeWindow _window;
    private readonly FileDropTarget _dropTarget;
    private readonly GroupItemGrid _grid;
    private Win32.Rect _beforeDrag;
    private Win32.Point _pointerOrigin;
    private GroupSnap? _groupSnap;
    private int _dragHit;
    private bool _captured;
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
    public int MinimumHeight => GroupItemGrid.MinimumHeight(Group.Members.Count, Scale);

    public GroupWindow(IGroupWindowActions actions, nint owner, DesktopGroup group, Win32.Rect bounds)
    {
        _actions = actions;
        Group = group;
        _grid = new GroupItemGrid(actions.FindVisual);
        _window = new NativeWindow(group.Title, 0x80000000, 0x08000080, bounds, owner, Procedure);
        _dpi = Math.Max(96u, Win32.GetDpiForWindow(Handle));
        uint disabledRendering = 1;
        Win32.DwmSetWindowAttribute(Handle, 2, in disabledRendering, sizeof(uint));
        try
        {
            UpdateWindowRegion();
            _dropTarget = new FileDropTarget(Handle, () => _actions.CanEdit, () => Group.MoveShortcutsOnDrop,
                files => _actions.AddDroppedFiles(Group.Id, files), HighlightDrop);
        }
        catch { _window.Dispose(); throw; }
        Win32.ShowWindow(Handle, 4);
    }

    public void SetBounds(Win32.Rect bounds)
    {
        Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);
    }

    private void UpdateWindowRegion()
    {
        var client = Client;
        if (client.Width <= 0 || client.Height <= 0) return;
        int radius = Scale(Group.CornerStyle switch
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

    public Win32.Point FitGrid(Win32.Rect workArea) => GroupItemGrid.Fit(Group.Members.Count, Client, workArea, Scale);

    public void ResetGrid() { _grid.Reset(); Invalidate(); }

    public void ClearSelection()
    {
        if (SelectedItem is null) return;
        _grid.Select(null);
        Invalidate();
    }

    public void PlaceAboveDesktop(nint desktop)
    {
        if (_captured || Win32.IsWindow(desktop) == 0) return;
        nint previous = Win32.GetWindow(desktop, 3);
        if (previous == Handle) return;
        Win32.SetWindowPos(Handle, previous, 0, 0, 0, 0, 0x13);
        Win32.ShowWindow(Handle, 4);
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
            if (!_grid.TryScrollTo(client, Client, Group.Members.Count, Scale))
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
        if (_dragHit == 2) Win32.SetForegroundWindow(Handle);
        _captured = true;
        Win32.SetCapture(Handle);
        Win32.SetTimer(Handle, 1, 40, 0);
        Invalidate();
    }

    private void UpdateManipulation(Win32.Point pointer)
    {
        int dx = pointer.X - _pointerOrigin.X, dy = pointer.Y - _pointerOrigin.Y;
        if (_dragItem is { } item)
        {
            if (!_itemDragging && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
            {
                try { _dragPreview = new GroupItemDragPreview(_actions.FindVisual(item), pointer, Scale(48)); }
                catch { EndManipulation(true); throw; }
                _itemDragging = true;
            }
            _dragPreview?.Move(pointer);
            UpdateItemDragTarget(pointer);
            return;
        }
        var bounds = _beforeDrag;
        if (_dragHit == 2)
        {
            double scale = (double)_dpi / _startDpi;
            int x = pointer.X - (int)Math.Round((_pointerOrigin.X - bounds.Left) * scale);
            int y = pointer.Y - (int)Math.Round((_pointerOrigin.Y - bounds.Top) * scale);
            bounds = new(x, y, (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
            if (_groupSnap is null && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
                _groupSnap = _actions.CreateGroupSnap(this);
            if (_groupSnap is not null) bounds = _groupSnap.Apply(bounds);
        }
        else
        {
            int minimumHeight = MinimumHeight;
            if (_dragHit is 10 or 13 or 16) bounds.Left = Math.Min(bounds.Left + dx, bounds.Right - Scale(140));
            if (_dragHit is 11 or 14 or 17) bounds.Right = Math.Max(bounds.Right + dx, bounds.Left + Scale(140));
            if (_dragHit is 12 or 13 or 14) bounds.Top = Math.Min(bounds.Top + dy, bounds.Bottom - minimumHeight);
            if (_dragHit is 15 or 16 or 17) bounds.Bottom = Math.Max(bounds.Bottom + dy, bounds.Top + minimumHeight);
        }
        SetBounds(bounds);
    }

    private void EndManipulation(bool cancel, Win32.Point? releasePoint = null)
    {
        if (!_captured) return;
        string? item = _dragItem;
        bool dropItem = _itemDragging && !cancel;
        _dragItem = null;
        _groupSnap = null;
        _itemDragging = false;
        _dragPreview?.Dispose();
        _dragPreview = null;
        SetHoveredGroup(null);
        _captured = false;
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
        _grid.Hit(client, Client, Group.Members, Scale) : null;

    private void Paint()
    {
        nint dc = Win32.BeginPaint(Handle, out var paint);
        try
        {
            var rect = Client;
            int header = Scale(GroupItemGrid.HeaderHeight);
            bool movingOrResizing = _captured && _dragItem is null;
            bool dropHighlight = _dropHighlight || _itemDropHighlight;
            Fill(dc, rect, dropHighlight || movingOrResizing ? 0xFFCD60u : 0x55504Bu);
            int border = Scale(2);
            var inner = new Win32.Rect(border, border, rect.Width - border * 2, rect.Height - border * 2);
            int innerRadius = Math.Max(0, _windowRegion.Radius - border);
            Fill(dc, inner, 0x34312E, innerRadius);
            Fill(dc, inner, dropHighlight ? 0x4C3D2Cu : 0x292725u, innerRadius, header);
            string text = dropHighlight
                ? (_itemDropHighlight || Group.MoveShortcutsOnDrop ? "松开以移入" : "松开以加入")
                : Group.Title;
            bool showMoveBadge = !dropHighlight && Group.MoveShortcutsOnDrop;
            int titleRightMargin = showMoveBadge ? 114 : 78;
            DrawLabel(dc, text, new(Scale(12), 0, rect.Width - Scale(titleRightMargin), header), 14, 600, 0xF7F5F3);
            if (showMoveBadge)
                DrawLabel(dc, "移入", new(rect.Width - Scale(104), 0, Scale(34), header), 11, 600, 0xFFCD60u);
            DrawLabel(dc, Group.Members.Count.ToString(), new(rect.Width - Scale(64), 0, Scale(24), header), 12, 400, 0xBCB7B2);
            DrawLabel(dc, "···", new(rect.Width - Scale(35), 0, Scale(27), header), 18, 600, 0xE6E3DF);
            _grid.Paint(dc, rect, Group.Members, Scale);
        }
        finally { Win32.EndPaint(Handle, in paint); }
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
        nint font = Win32.CreateFont(-Scale(size), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI Variable Text");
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
            case 0x0200: if (_captured) UpdateManipulation(ToScreen(MousePoint(lp))); return 0;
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
                _grid.Scroll(-(_wheelDelta / 120), Client, Group.Members.Count, Scale);
                _wheelDelta %= 120;
                Invalidate();
                return 0;
            case 0x0215: if (_captured && Win32.GetCapture() != Handle) EndManipulation(true); return 0;
            case 0x001F: EndManipulation(true); return 0;
            case 0x0100 when wp == 0x1B && _captured: EndManipulation(true); return 0;
            case 0x0113:
                if (Win32.GetAsyncKeyState(0x1B) < 0 || Win32.GetAsyncKeyState(0x02) < 0)
                    EndManipulation(true);
                return 0;
            case 0x0020:
                Win32.GetCursorPos(out var pointer);
                if (_dragItem is not null) { UpdateItemDragTarget(pointer); return 1; }
                int hit = HitTest(pointer);
                int cursor = hit switch { 10 or 11 => 32644, 12 or 15 => 32645, 13 or 17 => 32642, 14 or 16 => 32643, _ => 32512 };
                Win32.SetCursor(Win32.LoadCursor(0, cursor));
                return 1;
            case 0x0005: UpdateWindowRegion(); Invalidate(); return 0;
            case 0x02E0:
                _dpi = Math.Max(96u, (uint)(wp & 0xFFFF));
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
        Group = group;
        UpdateWindowRegion();
        if (_grid.Selected is { } selected && !group.Members.Contains(selected, StringComparer.OrdinalIgnoreCase))
            _grid.Select(null);
        Invalidate();
    }
    public void Dispose()
    {
        EndManipulation(true);
        Win32.KillTimer(Handle, 1);
        _dropTarget.Dispose();
        _window.Dispose();
    }
}
