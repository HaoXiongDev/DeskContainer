using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow : IDisposable
{
    private const uint SnapGlowTimer = 2;
    private const uint DpiDragMessage = 0x8010;
    private const uint ResizeFrameIntervalMs = 8;
    private static readonly long ResizeFrameTicks = Stopwatch.Frequency * ResizeFrameIntervalMs / 1000;
    private readonly IGroupWindowActions _actions;
    private readonly DesktopSurfaceWindow _window;
    private readonly FileDropTarget _dropTarget;
    private readonly GroupItemGrid _grid;
    private IReadOnlyList<string> _visibleMembers;
    private GroupAppearanceSettings _appearance;
    private int? _previewTransparency;
    private bool _light, _presented, _presentingBounds;
    private Win32.Rect _beforeDrag;
    private Win32.Rect? _resizeCanvas;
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
    private GlowSide? HorizontalResizeEdge => _dragHit switch
    {
        10 or 13 or 16 => GlowSide.Left,
        11 or 14 or 17 => GlowSide.Right,
        _ => null,
    };
    private GlowSide? VerticalResizeEdge => _dragHit switch
    {
        12 or 13 or 14 => GlowSide.Top,
        15 or 16 or 17 => GlowSide.Bottom,
        _ => null,
    };
    private long _nextResizeFrame;
    private string? _dragItem;
    private DragIcon _dragIcon;
    private bool _itemDragging;
    private GroupItemDragPreview? _dragPreview;
    private string? _itemMenuPressed;
    private string? _insertBefore;
    private bool _externalDropAddsItems;
    private GroupWindow? _hoveredGroup;
    private GroupContact? _fileDropContact, _itemDropContact, _mergeContact, _reflectedContact;
    private Win32.Point _mergePointer;
    private int _mergeIncomingCount;
    private int _tabWheelDelta;
    private uint _dpi = 96;
    private uint _startDpi;
    private GroupWindowLayout _layout;
    public DesktopGroup Group => _layout.Active;
    public DesktopGroup Anchor => _layout.Anchor;
    public IReadOnlyList<DesktopGroup> Tabs => _layout.Tabs;
    public nint Handle => _window.Handle;
    public Task WhenRendered() => _window.WhenRendered();
    public bool IsManipulating => _captured;
    internal GroupWindow? CurrentMergeTarget => _mergeTarget;
    public Win32.Rect Bounds => new((int)MathF.Floor(_cardX), (int)MathF.Floor(_cardY),
        (int)MathF.Ceiling(_cardX + _cardWidth) - (int)MathF.Floor(_cardX),
        (int)MathF.Ceiling(_cardY + _cardHeight) - (int)MathF.Floor(_cardY));
    private int Scale(int value) => (int)Math.Round(value * _dpi / 96d);
    private Win32.Rect Client => new(0, 0, _layoutBounds.Width, _layoutBounds.Height);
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
        _layoutBounds = bounds;
        UpdateCardGeometry(bounds.Left, bounds.Top, bounds.Width, bounds.Height, 1);
        _visibleMembers = actions.VisibleMembers(Group);
        _grid = new GroupItemGrid(actions.FindVisual, actions.GetItemGridMetrics(_dpi), actions.IsDesktopCut);
        // WS_EX_TOOLWINDOW only: a press must be able to take the foreground back from an elevated
        // window such as Task Manager, otherwise the pointer capture and key state stay unavailable.
        _window = new DesktopSurfaceWindow(Group.Title, 0x80, bounds, owner, Procedure, AppLog.WindowProcedureFailed);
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
                (data, point) => _actions.AcceptGroupDrop(data, this, point), CanAcceptFiles, PreviewInsertion);
            _dropTarget.ConfigureApplicationDrop(ApplicationAt, ShowApplicationDrop);
        }
        catch { _window.Dispose(); throw; }
    }

    public void SetAppearance(GroupAppearanceSettings appearance, bool light)
    {
        // Corner changes only update the composition clip, outline and hit geometry.
        _foregroundDirty |= _light != light || _appearance.IconStyle != appearance.IconStyle ||
            _appearance.BackgroundTransparency != appearance.BackgroundTransparency;
        _appearance = appearance;
        _light = light;
        _compositionFrame?.RefreshAccent();
        Win32.InvalidateRect(Handle, 0, 0);
    }

    public void SetTransparencyPreview(int? transparency)
    {
        if (_previewTransparency == transparency) return;
        _previewTransparency = transparency;
        Invalidate();
    }

    public void RefreshDisplay(Win32.Rect bounds, uint dpi)
    {
        _dpi = dpi;
        _grid.Layout = _actions.GetItemGridMetrics(dpi);
        _foregroundDirty = true;
        _presented = false;
        _compositionFrame?.InvalidateWindowGeometry();
        EnsureActiveTabVisible(bounds.Width);
        SetBounds(bounds);
    }

    public void SetBounds(Win32.Rect bounds) => SetBounds(bounds, synchronizeOrigin: false);

    private void SetBounds(Win32.Rect bounds, bool synchronizeOrigin)
    {
        var current = _layoutBounds;
        if (current.Equals(bounds) && _presented) return;
        _layoutBounds = bounds;
        // Height changes are handled separately by the content layer.
        _foregroundDirty |= current.Width != bounds.Width;
        if (!_captured && !_openness.IsMoving) UpdateExpansionDirection();
        RenderFrame(synchronizeOrigin);
        if (_collapseEnabled && !_captured) _actions.GroupPresentationChanged(this, opened: false);
    }

    public Win32.Point FitGrid(Win32.Rect workArea) => _grid.Fit(_visibleMembers.Count, Client, workArea, Scale);

    public void RefreshMembers()
    {
        var members = _actions.VisibleMembers(Group);
        if (!_visibleMembers.SequenceEqual(members, StringComparer.OrdinalIgnoreCase))
            ReflowItems(members);
        _visibleMembers = members;
        if (_visibleMembers.Count == 0) _grid.Reset();
        if (_grid.Selected is { } selected && !_visibleMembers.Contains(selected, StringComparer.OrdinalIgnoreCase))
            _grid.Select(null);
        Invalidate();
    }

    public void CancelManipulation() => EndManipulation(true);

    public string? MemberAt(Win32.Point screen)
    {
        return ItemAt(screen);
    }

    public Win32.Rect? ItemLabelAnchor(Win32.Point screen)
    {
        if (ItemAt(screen) is null) return null;
        var cell = _grid.CellAt(ContentPoint(CardPoint(screen)), Client, _visibleMembers.Count, Scale);
        return LabelBounds(cell);
    }

    internal Win32.Rect? LabelFor(string name)
    {
        var viewport = _grid.Viewport(Client, _visibleMembers.Count, Scale);
        for (int i = 0; i < _visibleMembers.Count; i++)
            if (StringComparer.OrdinalIgnoreCase.Equals(name, _visibleMembers[i]))
            {
                var cell = _grid.Reveal(viewport, i);
                if (_grid.Offset != viewport.Offset) Invalidate();
                return LabelBounds(cell);
            }
        return null;
    }

    private Win32.Rect LabelBounds(Win32.Rect cell)
    {
        return ContentRectToScreen(new(cell.Left, cell.Top + _grid.Layout.Geometry.IconSize + Scale(4),
            cell.Width, _grid.Layout.Font.LineHeight));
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

    private bool CanAcceptFiles(string[] names)
    {
        if (!_actions.CanAcceptGroupFiles(names)) return false;
        _externalDropAddsItems = AddsItems(_visibleMembers, names);
        return true;
    }

    internal static bool AddsItems(IReadOnlyList<string> members, ReadOnlySpan<string> names)
    {
        foreach (string name in names)
            if (!members.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void HighlightDrop(Win32.Point? point)
    {
        bool show = point.HasValue && (_actions.DraggedDesktopNames is { } names
            ? AddsItems(_visibleMembers, names) : _externalDropAddsItems);
        UpdateContact(ref _fileDropContact, show ? point : null);
    }

    private void PreviewInsertion(Win32.Point? point)
    {
        string? before = point is { } screen ? InsertBeforeAt(screen) : null;
        string? moving = point.HasValue && _actions.DraggedDesktopNames is [var name] &&
            _visibleMembers.Contains(name, StringComparer.OrdinalIgnoreCase) ? name : null;
        if (string.Equals(_insertBefore, before, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_previewItem, moving, StringComparison.OrdinalIgnoreCase)) return;
        _insertBefore = before;
        if (moving is not null || _previewItem is not null)
        {
            _previewItem = moving;
            ReflowItems(_visibleMembers);
        }
        Invalidate();
    }

    private void UpdateContact(ref GroupContact? contact, Win32.Point? point)
    {
        GroupContact? next = point is { } screen ? GroupContact.AtPointer(Bounds, screen, contact?.Side) : null;
        if (contact == next) return;
        bool activeChanged = contact.HasValue != next.HasValue;
        contact = next;
        if (activeChanged)
        {
            _mergeIncomingCount = next.HasValue ? 1 : 0;
            UpdateMergeVisualState();
        }
        Win32.InvalidateRect(Handle, 0, 0);
    }

    private int HitTest(Win32.Point screen)
    {
        var point = CardPoint(screen);
        int x = point.X, y = point.Y;
        if (x < 0 || y < 0 || x >= Client.Width || y >= _cardHeight) return OutsideHit;
        int edge = Scale(8);
        if (!IsCollapsed && !_openness.IsMoving)
        {
            if (x < edge) return y < edge ? 13 : y >= Client.Height - edge ? 16 : 10;
            if (x >= Client.Width - edge) return y < edge ? 14 : y >= Client.Height - edge ? 17 : 11;
            if (y < edge) return 12;
            if (y >= Client.Height - edge) return 15;
        }
        if (y >= HeaderHeight) return _cardProgress > 0 ? 0 : OutsideHit;
        return TabHeaderHit(x, Client.Width);
    }

    private void BeginManipulation(Win32.Point client) => BeginManipulationAtScreen(ToScreen(client));

    // Starts the gesture from a screen point. A press can be swallowed by another window or process
    // that holds the mouse capture; the polling timer then keeps the gesture alive.
    internal void BeginManipulationAtScreen(Win32.Point screen)
    {
        if (_captured) return;
        _pointerOrigin = screen;
        _dragHit = HitTest(_pointerOrigin);
        if (_dragHit == OutsideHit) return;
        _actions.GroupPressed(this);
        if (HandleTabHeaderPress(CardPoint(_pointerOrigin))) return;
        if (_dragHit == 0)
        {
            _grid.StopScroll();
            var grabPoint = ContentPoint(CardPoint(_pointerOrigin));
            if (!_grid.TryScrollTo(grabPoint, Client, _visibleMembers.Count, Scale))
            {
                _grid.Select(ItemAt(_pointerOrigin));
                if (_grid.Selected is { } item && _actions.CanEdit)
                {
                    _dragItem = item;
                    _pressedItem = item;
                    _press.Retarget(1, GroupMotion.Feedback);
                    ScheduleAnimation();
                    var cell = _grid.CellAt(grabPoint, Client, _visibleMembers.Count, Scale);
                    var icon = GroupItemGrid.IconBounds(cell, _grid.Layout.Geometry.IconSize, Scale);
                    _dragIcon = new(_actions.FindVisual(item), ContentRectToScreen(icon), _pointerOrigin,
                        ContentRectToScreen(cell));
                    CaptureDrag();
                }
            }
            Invalidate();
            return;
        }
        if (!_actions.CanEdit) return;
        if (_snap.IsMoving)
        {
            _layoutBounds = PresentedBounds();
            _snap.Settle();
        }
        _beforeDrag = ExpandedBounds;
        if (_dragHit >= 10)
        {
            // Reserve the moving origin once, keeping the grab offset at the work area edge.
            var card = Bounds;
            var canvas = card;
            bool left = HorizontalResizeEdge == GlowSide.Left;
            bool top = VerticalResizeEdge == GlowSide.Top;
            if ((left || top) && DesktopCoordinates.GetWorkArea(Handle, _pointerOrigin) is { } work)
            {
                if (left) canvas.Left = Math.Min(card.Left, work.Left - (_pointerOrigin.X - card.Left));
                if (top) canvas.Top = Math.Min(card.Top, work.Top - (_pointerOrigin.Y - card.Top));
            }
            _resizeCanvas = canvas;
            if (!canvas.Equals(card)) RenderFrame(synchronizeOrigin: true);
        }
        CaptureDrag();
        if (MovingWindow) Invalidate();
    }

    private void CaptureDrag()
    {
        _captured = true;
        _startDpi = _dpi;
        _lastDragPointer = _pointerOrigin;
        _dragButton = DesktopMouse.PrimaryVirtualKey;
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

    private void UpdateManipulation(Win32.Point pointer, bool isFinalSample = false)
    {
        _lastDragPointer = pointer;
        int dx = pointer.X - _pointerOrigin.X, dy = pointer.Y - _pointerOrigin.Y;
        if (_pressedTab is not null)
        {
            if (!isFinalSample || _dragPreview is not null) UpdateTabDrag(pointer);
            return;
        }
        if (_dragItem is { } item)
        {
            if (!isFinalSample && !_itemDragging && DesktopMouse.IsOutsideDragArea(_pointerOrigin, pointer, _startDpi))
            {
                if (_actions.UseDesktopOleDrag)
                {
                    var icon = _dragIcon;
                    EndManipulation(true);
                    _actions.DragGroupItem(item, icon);
                    _actions.GroupPointerLeft(this);
                    return;
                }
                try { _dragPreview = new GroupItemDragPreview(_dragIcon, pointer); }
                catch { EndManipulation(true); throw; }
                _itemDragging = true;
            }
            _dragPreview?.Move(pointer);
            UpdateItemDragTarget(pointer);
            return;
        }
        var bounds = _beforeDrag;
        if (MovingWindow)
        {
            if (_groupSnap is null && (Math.Abs(dx) >= Scale(4) || Math.Abs(dy) >= Scale(4)))
                _groupSnap = _actions.CreateGroupSnap(this);
            double scale = (double)_dpi / _startDpi;
            bounds = GroupPlacement.DragBounds(bounds.ToLayout(), _pointerOrigin.ToLayout(), pointer.ToLayout(), scale).ToWin32();
            var footprint = LayoutFootprint(bounds);
            SetMergeTarget(_groupSnap is null ? null : _actions.FindWindowMergeTarget(this, footprint, pointer), pointer, footprint);
            if (_groupSnap is not null && _mergeTarget is null)
            {
                var snapped = _groupSnap.Apply(footprint.ToLayout());
                if (_lift.Target == 0)
                {
                    _lift.Retarget(1, GroupMotion.Feedback);
                    ScheduleAnimation();
                }
                if (isFinalSample && (snapped.Left != footprint.Left || snapped.Top != footprint.Top))
                {
                    _snapOffset = new(footprint.Left - snapped.Left, footprint.Top - snapped.Top);
                    _snap = new(0);
                    _snap.Retarget(1);
                    ScheduleAnimation();
                    bounds = new(bounds.Left - _snapOffset.X, bounds.Top - _snapOffset.Y, bounds.Width, bounds.Height);
                }
            }
        }
        else
        {
            var minimum = MinimumSize;
            var horizontal = HorizontalResizeEdge;
            var vertical = VerticalResizeEdge;
            bounds = GroupPlacement.ResizeBounds(bounds.ToLayout(), new(dx, dy), minimum.ToLayout(),
                horizontal, vertical).ToWin32();
            if (_groupSnap is null && !bounds.Equals(_beforeDrag))
                _groupSnap = _actions.CreateGroupSnap(this);
            if (_groupSnap is not null)
            {
                // An upward-expanded group is rendered above its stored anchor.
                var footprint = LayoutFootprint(bounds);
                var resized = _groupSnap.ApplyResize(footprint.ToLayout(), horizontal, vertical, minimum.X, minimum.Y);
                bounds = new(resized.Left, resized.Top + (bounds.Top - footprint.Top), resized.Width, resized.Height);
            }
        }
        var actualBounds = ExpandedBounds;
        if (!actualBounds.Equals(bounds))
        {
            SetBounds(bounds);
            actualBounds = ExpandedBounds;
        }
        if (!isFinalSample && _groupSnap is { GlowEnabled: true } snap)
        {
            var (horizontal, vertical) = _mergeTarget is null ? snap.GetGlow(LayoutFootprint(actualBounds).ToLayout()) : default;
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
        if (item is not null || _lift.Target != 0)
        {
            _press.Retarget(0, GroupMotion.Feedback);
            _lift.Retarget(0, GroupMotion.Feedback);
            ScheduleAnimation();
        }
        _dragIcon = default;
        if (_groupSnap is { GlowEnabled: true }) _actions.UpdateGroupSnapGlow(this, null, null);
        _groupSnap = null;
        _itemDragging = false;
        _dragPreview?.Dispose();
        _dragPreview = null;
        SetHoveredGroup(null);
        SetMergeTarget(null);
        _captured = false;
        bool wasResizing = _resizeCanvas.HasValue;
        bool trimCanvas = _resizeCanvas is { } canvas && !canvas.Equals(Bounds);
        _resizeCanvas = null;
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
            _actions.GroupPointerLeft(this);
            return;
        }
        if (item is not null)
        {
            Win32.SetCursor(Win32.LoadCursor(0, 32512));
            if (dropItem && releasePoint is { } point)
                _actions.DropItem(this, item, point);
            if (!cancel) _actions.GroupPointerLeft(this);
            return;
        }
        if (!cancel && mergeTarget is not null)
        {
            var dropPoint = releasePoint ?? new Win32.Point(
                mergeTarget.Bounds.Left + mergeTarget.Bounds.Width / 2,
                mergeTarget.Bounds.Top + mergeTarget.Bounds.Height / 2);
            if (_actions.MergeGroups(this, mergeTarget, dropPoint)) return;
            cancel = true;
        }
        if (cancel) SetBounds(_beforeDrag, synchronizeOrigin: trimCanvas);
        if (trimCanvas) RenderFrame(synchronizeOrigin: true);
        if (!cancel && !ExpandedBounds.Equals(_beforeDrag))
        {
            if (!IsCollapsed && !_temporaryExpanded && !_openness.IsMoving && _expandOffset != 0)
                SetBounds(RestingBounds);
            _actions.SaveGroupBounds(this);
        }
        if (!wasResizing) Invalidate();
        if (_collapseEnabled) _actions.GroupPresentationChanged(this, opened: false);
        if (!cancel) _actions.GroupPointerLeft(this);
    }

    private void UpdateItemDragTarget(Win32.Point point)
    {
        if (!_itemDragging || _dragItem is null) return;
        var (group, desktop) = _actions.FindItemDropTarget(point);
        SetHoveredGroup(group is not null && AddsItems(group._visibleMembers, [_dragItem]) ? group : null, point);
        Win32.SetCursor(Win32.LoadCursor(0, group is not null || desktop ? 32646 : 32648));
    }

    private void SetHoveredGroup(GroupWindow? group, Win32.Point? point = null)
    {
        if (_hoveredGroup != group)
        {
            if (_hoveredGroup is { } previous) previous.UpdateContact(ref previous._itemDropContact, null);
            _hoveredGroup = group;
        }
        if (group is not null) group.UpdateContact(ref group._itemDropContact, point);
    }

    private Win32.Point ToScreen(Win32.Point client)
    {
        Win32.ClientToScreen(Handle, ref client);
        return client;
    }

    private static Win32.Point MousePoint(nint parameter) =>
        new(unchecked((short)parameter), unchecked((short)(parameter >> 16)));

    private string? ItemAt(Win32.Point screen) => HitTest(screen) == 0 ?
        _grid.Hit(ContentPoint(CardPoint(screen)), Client, _visibleMembers, Scale) : null;

    public void SetSnapGlow(EdgeGlow? horizontal, EdgeGlow? vertical, long now)
    {
        bool changed = _horizontalGlow.Set(horizontal, now);
        changed |= _verticalGlow.Set(vertical, now);
        if (!changed) return;
        UpdateSnapGlowTimer(now);
        Win32.InvalidateRect(Handle, 0, 0);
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

    private bool RenderFrame(bool synchronizeOrigin = false)
    {
        if (_presentingBounds) return _presented;
        var bounds = PresentedBounds();
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        var contact = _mergeContact ?? _fileDropContact ?? _itemDropContact;
        var cue = _mergeContact.HasValue ? GroupDropCue.Merge : contact.HasValue ? GroupDropCue.Add : GroupDropCue.None;
        var palette = GroupPalette.ForTheme(_light);
        int transparency = GroupAppearanceSettings.ClampBackgroundTransparency(_previewTransparency ?? _appearance.BackgroundTransparency);
        _presentingBounds = true;
        try
        {
            return _presented = RenderCompositionFrame(bounds, HeaderHeight, transparency, palette, cue,
                contact ?? _reflectedContact, synchronizeOrigin);
        }
        finally { _presentingBounds = false; }
    }

    private void DrawLabel(CompositionInk ink, string text, Win32.Rect bounds, int size, int weight, uint color, bool centered = false)
    {
        int transparency = _previewTransparency ?? _appearance.BackgroundTransparency;
        int alpha = (int)Math.Round(255 * GroupAppearanceSettings.GetTextShadowOpacity(transparency));
        ink.DrawText(text, bounds, Scale(size), weight, GroupCompositionFrame.Argb(color), centered, middle: true,
            shadow: alpha == 0 ? 0 : Scale(1), shadowColor: GroupCompositionFrame.Argb(_light ? 0xFFFFFFu : 0u, alpha));
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x000F: RenderFrame(); break;
            case 0x0014: return 1;
            case 0x0083:
            case 0x0085: return 0;
            case 0x0086: return 1;
            case 0x0084:
            {
                var screenPoint = MousePoint(lp);
                return LayoutGeometry.ContainsRoundedRect(screenPoint.X - _cardX, screenPoint.Y - _cardY,
                    _cardWidth, _cardHeight, _cardRadius) ? 1 : -1;
            }
            case 0x0201: BeginManipulation(MousePoint(lp)); return 0;
            case 0x0200:
                if (!_captured)
                {
                    BeginPointerTracking();
                    SetHover(true);
                    return 0;
                }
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
                    // Match the screen coordinates used by ApplyPendingResize even if
                    // the canvas origin moved after the button message was queued.
                    var releasePoint = _resizeCanvas.HasValue && Win32.GetCursorPos(out var resizePointer) != 0
                        ? resizePointer : ToScreen(MousePoint(lp));
                    UpdateManipulation(releasePoint, isFinalSample: true);
                    EndManipulation(false, releasePoint);
                }
                return 0;
            case 0x0203:
                EndManipulation(true);
                var screen = ToScreen(MousePoint(lp));
                int doubleClickHit = HitTest(screen);
                if (TabAtScreen(screen) is { } tab)
                    _actions.RenameGroup(tab, TabScreenBounds(tab));
                else if (doubleClickHit == 2 && IsGroupTitleName(CardPoint(screen)))
                {
                    var origin = CardToScreen(new(0, 0));
                    _actions.RenameGroup(Group.Id, new(origin.X, origin.Y, Bounds.Width, HeaderHeight));
                }
                else if (_collapseEnabled && _actions.CanEdit && doubleClickHit is 2 or MoveGripHit)
                    ToggleCollapse();
                else if (ItemAt(screen) is { } name) _actions.OpenItem(this, name);
                return 0;
            case 0x02A3: // WM_MOUSELEAVE
                _trackingMouse = false;
                SetHover(false);
                _actions.GroupPointerLeft(this);
                return 0;
            case 0x020A:
                int delta = unchecked((short)(wp >> 16));
                if (Tabs.Count > 1 && IsTabHeader(MousePoint(lp)))
                {
                    _tabWheelDelta += delta;
                    ScrollTabs(-(_tabWheelDelta / 120));
                    _tabWheelDelta %= 120;
                    Invalidate();
                }
                else if (HitTest(MousePoint(lp)) == 0)
                {
                    _grid.Scroll(delta, Client, _visibleMembers.Count, Scale);
                    if (_grid.IsScrolling) RequestAnimationFrame();
                }
                return 0;
            case 0x0215:
                // Another window, or a process at a higher integrity level such as Task Manager, can hold
                // or take the mouse capture. While the button is still held, keep the gesture and let the
                // polling timer follow the cursor instead of silently dropping the drag.
                if (_captured && Win32.GetCapture() != Handle &&
                    !_actions.IsPointerButtonHeld(DesktopMouse.PrimaryVirtualKey))
                    EndManipulation(true);
                return 0;
            case 0x001F: _titleMenuPressed = false; EndManipulation(true); return 0;
            case 0x0100 when wp == 0x1B && _captured: EndManipulation(true); return 0;
            case 0x0100:
            case 0x0104 when wp is 0x0D or 0x79:
                if (!_captured && !IsCollapsed && Win32.GetForegroundWindow() == Handle &&
                    _actions.GroupKey(this, (int)wp, message == 0x0104 && (lp & (1 << 29)) != 0)) return 0;
                break;
            case 0x0113 when wp == SnapGlowTimer:
                long now = Environment.TickCount64;
                _horizontalGlow.Sample(now);
                _verticalGlow.Sample(now);
                UpdateSnapGlowTimer(now);
                Win32.InvalidateRect(Handle, 0, 0);
                return 0;
            case 0x0113:
                if (!_captured) return 0;
                int secondaryButton = _dragButton == DesktopMouse.LeftButton ?
                    DesktopMouse.RightButton : DesktopMouse.LeftButton;
                if (Win32.GetAsyncKeyState(0x1B) < 0 || _actions.IsPointerButtonHeld(secondaryButton))
                    EndManipulation(true);
                else if (Win32.GetCursorPos(out var dragPointer) == 0)
                {
                    // No reliable drop target while the input desktop is unavailable.
                    if (!_actions.IsPointerButtonHeld(_dragButton))
                        EndManipulation(_dragItem is not null || _pressedTab is not null || _mergeTarget is not null, _lastDragPointer);
                }
                else
                {
                    if (!_actions.IsPointerButtonHeld(_dragButton))
                    {
                        UpdateManipulation(dragPointer, isFinalSample: true);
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
            case 0x0005: // WM_SIZE from Windows, outside our own SetWindowPos.
                if (!_presentingBounds && wp != 1)
                {
                    _compositionFrame?.InvalidateWindowGeometry();
                    Invalidate();
                }
                return 0;
            case 0x031A:
            case 0x0015:
                _compositionFrame?.RefreshAccent();
                _grid.UpdateSelectionTheme();
                Invalidate();
                return 0;
            case 0x02E0:
                _compositionFrame?.InvalidateWindowGeometry();
                uint previousDpi = _dpi;
                _dpi = Math.Max(96u, (uint)(wp & 0xFFFF));
                _grid.Layout = _actions.GetItemGridMetrics(_dpi);
                if (_dragItem is not null || _pressedTab is not null) { Invalidate(); return 0; }
                if (_presentingBounds)
                {
                    if (_captured && MovingWindow) Win32.PostMessage(Handle, DpiDragMessage, 0, 0);
                    Invalidate();
                    return 0;
                }
                if (!_captured)
                {
                    var suggested = *(Win32.Rect*)lp;
                    if (_collapseEnabled)
                    {
                        double ratio = (double)_dpi / previousDpi;
                        SetBounds(new(_layoutBounds.Left, _layoutBounds.Top, (int)Math.Round(_layoutBounds.Width * ratio),
                            (int)Math.Round(_layoutBounds.Height * ratio)));
                    }
                    else SetBounds(suggested);
                }
                else if (MovingWindow)
                {
                    Win32.GetCursorPos(out var currentPointer);
                    UpdateManipulation(currentPointer);
                }
                Invalidate();
                return 0;
            case DpiDragMessage:
                if (_captured && MovingWindow && Win32.GetCursorPos(out var dpiPointer) != 0)
                    UpdateManipulation(dpiPointer);
                return 0;
            case 0x0204:
            case 0x0206:
                _actions.GroupPressed(this);
                _titleMenuPressed = !_captured && IsTitleBar(MousePoint(lp));
                _itemMenuPressed = !_captured && !_titleMenuPressed ? MemberAt(ToScreen(MousePoint(lp))) : null;
                return 0;
            case 0x0205:
                bool showMenu = _titleMenuPressed && IsTitleBar(MousePoint(lp));
                _titleMenuPressed = false;
                if (_captured) { EndManipulation(true); return 0; }
                string? contextItem = _itemMenuPressed;
                _itemMenuPressed = null;
                if (showMenu) _actions.ShowGroupMenu(this);
                else if (contextItem is not null &&
                    DesktopMouse.TryGetScreenPoint(Handle, lp, out var contextEnd) &&
                    string.Equals(contextItem, MemberAt(contextEnd), StringComparison.OrdinalIgnoreCase))
                {
                    _grid.Select(contextItem);
                    Invalidate();
                    _actions.ShowGroupItemMenu(this, contextItem, contextEnd);
                    _actions.GroupPointerLeft(this);
                }
                return 0;
            case 0x007B: return 0;
            case 0x0021: return 1; // MA_ACTIVATE: take the foreground back instead of eating the first click.
            case 0x0046:
                // A click may activate a group, but it must never raise it above Task Manager or a normal
                // application; explicit placement always passes SWP_NOACTIVATE and keeps its own Z order.
                var position = (Win32.WindowPosition*)lp;
                if (lp != 0 && (position->Flags & 0x10) == 0) position->Flags |= 0x4; // SWP_NOZORDER
                return 0;
            case 0x0010: return 0;
        }
        return null;
    }

    private bool IsTitleBar(Win32.Point client)
    {
        var point = CardPoint(ToScreen(client));
        return point.X >= 0 && point.X < Client.Width && point.Y >= 0 && point.Y < HeaderHeight;
    }

    public void Invalidate()
    {
        _foregroundDirty = true;
        Win32.InvalidateRect(Handle, 0, 0);
    }
    public void UpdateLayout(GroupWindowLayout layout)
    {
        bool wasCollapsed = Anchor.IsCollapsed;
        bool changedTab = Group.Id != layout.Active.Id;
        if (Group.Title != layout.Active.Title) Win32.SetWindowText(Handle, layout.Active.Title);
        if (changedTab && _compositionFrame is { } frame && !IsCollapsed && _actions.ClientAnimationsEnabled)
        {
            int direction = layout.Tabs.TakeWhile(tab => tab.Id != layout.Active.Id).Any(tab => tab.Id == Group.Id) ? 1 : -1;
            frame.BeginTabTransition(direction * Scale(8));
            _tab = new(0);
            _tab.Retarget(1);
            ScheduleAnimation();
        }
        _layout = layout;
        if (changedTab)
        {
            _grid.Select(null);
            _grid.Reset();
            _visibleMembers = [];
            _previewItem = _insertBefore = null;
            _itemOffsets.Clear();
        }
        EnsureActiveTabVisible(Client.Width);
        RefreshMembers();
        ApplyCollapsePreference(wasCollapsed);
    }
    public void Dispose()
    {
        EndManipulation(true);
        Win32.KillTimer(Handle, 1);
        Win32.KillTimer(Handle, SnapGlowTimer);
        _dropTarget.Dispose();
        _compositionFrame?.Dispose();
        _window.Dispose();
    }
}
