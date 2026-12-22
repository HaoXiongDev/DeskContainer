using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow
{
    private const int TabHit = 3, PreviousTabsHit = 4, NextTabsHit = 5, MoveGripHit = 6;
    private Guid? _pressedTab, _tabReorderTarget;
    private Win32.Rect _pressedTabBounds;
    private int _tabOffset;
    private GroupWindow? _mergeTarget;

    private GroupTabStrip MeasureTabs(int width) => GroupTabStrip.Measure(width - CollapseControlsWidth(width), Tabs.Count, _tabOffset, _dpi);

    internal bool ContainsTabDropPoint(Win32.Point point) => Bounds.ToLayout().Contains(point.ToLayout());

    private bool IsTabHeader(Win32.Point point)
    {
        var client = CardPoint(point);
        int edge = Scale(8);
        return client.X >= edge && client.X < Client.Width - edge &&
            client.Y >= edge && client.Y < HeaderHeight;
    }

    public Guid? TabAtScreen(Win32.Point point)
    {
        if (Tabs.Count <= 1 || !IsTabHeader(point)) return null;
        int index = MeasureTabs(Client.Width).IndexAt(CardPoint(point).X);
        return index < 0 ? null : Tabs[index].Id;
    }

    private Win32.Rect TabScreenBounds(Guid tabId)
    {
        var strip = MeasureTabs(Client.Width);
        int index = 0;
        while (index < Tabs.Count && Tabs[index].Id != tabId) index++;
        int header = Scale(GroupGridLayout.HeaderHeight);
        var bounds = strip.BoundsFor(index - strip.First, Scale(7), header - Scale(9));
        var origin = CardToScreen(new(bounds.Left, bounds.Top));
        return new(origin.X, origin.Y, bounds.Width, bounds.Height);
    }

    private int TabHeaderHit(int x, int width)
    {
        if (Tabs.Count <= 1) return 2;
        var strip = MeasureTabs(width);
        if (x < strip.Left - strip.ArrowWidth) return MoveGripHit;
        if (x < strip.Left) return PreviousTabsHit;
        if (x < strip.Right) return TabHit;
        return strip.ArrowWidth > 0 && x < strip.Right + strip.ArrowWidth ? NextTabsHit : MoveGripHit;
    }

    private bool HandleTabHeaderPress(Win32.Point point)
    {
        if (_dragHit is PreviousTabsHit or NextTabsHit)
        {
            ScrollTabs(_dragHit == PreviousTabsHit ? -1 : 1);
            return true;
        }
        if (_dragHit != TabHit) return false;
        var strip = MeasureTabs(Client.Width);
        int index = strip.IndexAt(point.X);
        if (index < 0) return true;
        if (!_actions.CanEdit)
        {
            _actions.SelectTab(this, Tabs[index].Id);
            return true;
        }
        _pressedTab = Tabs[index].Id;
        _pressedTabBounds = strip.BoundsFor(index - strip.First, Scale(8), Scale(30)).ToWin32();
        return false;
    }

    private void UpdateTabDrag(Win32.Point point)
    {
        if (_dragPreview is null)
        {
            if (!DesktopMouse.IsOutsideDragArea(_pointerOrigin, point, _startDpi)) return;
            var tab = Tabs.Single(group => group.Id == _pressedTab);
            var offset = CardToScreen(new(_pressedTabBounds.Left, _pressedTabBounds.Top));
            try
            {
                _dragPreview = new GroupItemDragPreview(tab.Title, point,
                    new(_pressedTabBounds.Width, _pressedTabBounds.Height),
                    new(offset.X - _pointerOrigin.X, offset.Y - _pointerOrigin.Y));
            }
            catch { EndManipulation(true); throw; }
        }
        _dragPreview.Move(point);
        var reorderTarget = TabAtScreen(point);
        _tabReorderTarget = reorderTarget == _pressedTab ? null : reorderTarget;
        SetMergeTarget(ContainsTabDropPoint(point) ? null : _actions.FindMergeTarget(this, point), point);
        Invalidate();
    }

    private Win32.Rect DetachedBounds(Win32.Point point) =>
        GroupPlacement.DragBounds(_beforeDrag.ToLayout(), _pointerOrigin.ToLayout(), point.ToLayout(), 1).ToWin32();

    private void SetMergeTarget(GroupWindow? target, Win32.Point pointer = default, Win32.Rect? movingBounds = null)
    {
        if (_mergeTarget != target)
        {
            _mergeTarget?.HighlightMerge(null);
            _mergeTarget = target;
            if (target is not null && movingBounds.HasValue) _window.PlaceAbove(target.Handle);
        }
        GroupContact? reflected = null;
        if (target is not null)
        {
            _mergePointer = pointer;
            target.UpdateMergePointer(pointer, movingBounds.HasValue ? _visibleMembers.Count : 1);
            if (movingBounds is { } source)
            {
                target.HighlightMerge(GroupContact.Between(target.Bounds, source));
                reflected = GroupContact.Between(source, target.Bounds);
            }
            else target.HighlightMerge(GroupContact.AtPointer(target.Bounds, pointer, target._mergeContact?.Side));
        }
        if (_reflectedContact == reflected)
        {
            if ((reflected.HasValue || target is not null) && !Animating)
                Win32.InvalidateRect(Handle, 0, 0);
            if (target is not null && !target.Animating)
                Win32.InvalidateRect(target.Handle, 0, 0);
            return;
        }
        bool headerChanged = _reflectedContact.HasValue != reflected.HasValue;
        _reflectedContact = reflected;
        if (headerChanged) UpdateMergeVisualState();
        Win32.InvalidateRect(Handle, 0, 0);
    }

    internal void UpdateMergePointer(Win32.Point pointer, int incomingCount)
    {
        _mergePointer = pointer;
        _mergeIncomingCount = incomingCount;
    }

    private void HighlightMerge(GroupContact? contact)
    {
        if (_mergeContact == contact) return;
        bool activeChanged = _mergeContact.HasValue != contact.HasValue;
        _mergeContact = contact;
        if (activeChanged) UpdateMergeVisualState();
        Win32.InvalidateRect(Handle, 0, 0);
    }

    private void ScrollTabs(int offset)
    {
        var strip = MeasureTabs(Client.Width);
        _tabOffset = Math.Clamp(strip.First + offset, 0, Tabs.Count - strip.Visible);
        Invalidate();
    }

    private void EnsureActiveTabVisible(int width)
    {
        var strip = MeasureTabs(width);
        int index = 0;
        while (Tabs[index].Id != Group.Id) index++;
        _tabOffset = Math.Clamp(strip.First, Math.Max(0, index - strip.Visible + 1),
            Math.Min(index, Tabs.Count - strip.Visible));
    }

    public void ShowTab(Guid id)
    {
        if (Tabs.FirstOrDefault(group => group.Id == id) is { } group)
            UpdateLayout(_layout with { Active = group });
    }

    private void DrawTabs(CompositionInk ink, int width, int header, GroupPalette palette)
    {
        var strip = MeasureTabs(width);
        int tabTop = Scale(7);
        int tabHeight = header - Scale(9);
        uint foreground = palette.Text;
        uint secondary = palette.SecondaryText;
        int gripLeft = Scale(8);
        DrawTabGrip(ink, new(gripLeft, tabTop, strip.Left - strip.ArrowWidth - gripLeft, tabHeight), foreground);
        if (strip.ArrowWidth != 0)
        {
            if (strip.First > 0)
                DrawLabel(ink, "‹", new(strip.Left - strip.ArrowWidth, 0, strip.ArrowWidth, header), 14, 600, secondary);
            if (strip.First + strip.Visible < Tabs.Count)
                DrawLabel(ink, "›", new(strip.Right, 0, strip.ArrowWidth, header), 14, 600, secondary);
        }

        for (int slot = 0; slot < strip.Visible; slot++)
        {
            var tab = Tabs[strip.First + slot];
            var bounds = strip.BoundsFor(slot, tabTop, tabHeight);
            bool active = tab.Id == Group.Id;
            int padding = Math.Min(Scale(6), bounds.Width / 4);
            var label = new Win32.Rect(bounds.Left + padding, bounds.Top, bounds.Width - 2 * padding, bounds.Height);
            DrawLabel(ink, tab.Title, label, 12, active ? 600 : 400, active ? foreground : secondary);
            if (active || tab.Id == _tabReorderTarget)
                ink.Fill(new(label.Left, bounds.Bottom - Scale(2), label.Width, Scale(2)),
                    GroupCompositionFrame.Argb(active ? palette.AccentText : palette.SecondaryText));
        }
    }

    private void DrawTabGrip(CompositionInk ink, Win32.Rect bounds, uint color)
    {
        int diameter = Math.Max(3, Scale(3));
        int pitch = Math.Max(diameter + 1, Scale(5));
        int x = bounds.Left + (bounds.Width - (pitch + diameter)) / 2;
        int y = bounds.Top + (bounds.Height - (2 * pitch + diameter)) / 2;
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 2; column++)
                ink.Fill(new(x + column * pitch, y + row * pitch, diameter, diameter),
                    GroupCompositionFrame.Argb(color), diameter / 2f);
    }
}
