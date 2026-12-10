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
    private bool _mergeHighlight;

    private GroupTabStrip MeasureTabs(int width) => GroupTabStrip.Measure(width, Tabs.Count, _tabOffset, _dpi);

    public bool IsMergeHeader(Win32.Point point)
    {
        var bounds = Bounds;
        int edge = Scale(8);
        return point.X >= bounds.Left + edge && point.X < bounds.Right - edge &&
            point.Y >= bounds.Top + edge && point.Y < bounds.Top + Scale(GroupGridLayout.HeaderHeight);
    }

    public Guid? TabAtScreen(Win32.Point point)
    {
        if (Tabs.Count <= 1 || !IsMergeHeader(point)) return null;
        int index = MeasureTabs(Client.Width).IndexAt(point.X - Bounds.Left);
        return index < 0 ? null : Tabs[index].Id;
    }

    private Win32.Rect TabScreenBounds(Guid tabId)
    {
        var strip = MeasureTabs(Client.Width);
        int index = 0;
        while (index < Tabs.Count && Tabs[index].Id != tabId) index++;
        int header = Scale(GroupGridLayout.HeaderHeight);
        var bounds = strip.BoundsFor(index - strip.First, Scale(7), header - Scale(9));
        var origin = ToScreen(new(bounds.Left, bounds.Top));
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

    private void UpdateTabDrag(Win32.Point point, int dx, int dy)
    {
        if (_dragPreview is null)
        {
            if (Math.Abs(dx) < Scale(4) && Math.Abs(dy) < Scale(4)) return;
            var tab = Tabs.Single(group => group.Id == _pressedTab);
            var offset = ToScreen(new(_pressedTabBounds.Left, _pressedTabBounds.Top));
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
        SetMergeTarget(Bounds.ToLayout().Contains(point.ToLayout()) ? null : _actions.FindMergeTarget(this, point));
        Invalidate();
    }

    private Win32.Rect DetachedBounds(Win32.Point point) =>
        GroupPlacement.DragBounds(_beforeDrag.ToLayout(), _pointerOrigin.ToLayout(), point.ToLayout(), 1).ToWin32();

    private void SetMergeTarget(GroupWindow? target)
    {
        if (_mergeTarget == target) return;
        if (_mergeTarget is { } old) old.HighlightMerge(false);
        _mergeTarget = target;
        if (_mergeTarget is { } current) current.HighlightMerge(true);
        Invalidate();
    }

    private void HighlightMerge(bool highlight)
    {
        _mergeHighlight = highlight;
        Invalidate();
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

    private void DrawTabs(nint dc, int width, int header, GroupPalette palette, bool textMask)
    {
        var strip = MeasureTabs(width);
        int tabTop = Scale(7);
        int tabHeight = header - Scale(9);
        uint foreground = textMask ? 0xFFFFFFu : palette.Text;
        uint secondary = textMask ? foreground : palette.SecondaryText;
        int gripLeft = Scale(8);
        if (!textMask)
            DrawTabGrip(dc, new(gripLeft, tabTop, strip.Left - strip.ArrowWidth - gripLeft, tabHeight), foreground);
        if (strip.ArrowWidth != 0)
        {
            if (strip.First > 0)
                DrawLabel(dc, "‹", new(strip.Left - strip.ArrowWidth, 0, strip.ArrowWidth, header), 14, 600, secondary);
            if (strip.First + strip.Visible < Tabs.Count)
                DrawLabel(dc, "›", new(strip.Right, 0, strip.ArrowWidth, header), 14, 600, secondary);
        }

        for (int slot = 0; slot < strip.Visible; slot++)
        {
            var tab = Tabs[strip.First + slot];
            var bounds = strip.BoundsFor(slot, tabTop, tabHeight);
            bool active = tab.Id == Group.Id;
            int padding = Math.Min(Scale(6), bounds.Width / 4);
            var label = new Win32.Rect(bounds.Left + padding, bounds.Top, bounds.Width - 2 * padding, bounds.Height);
            DrawLabel(dc, tab.Title, label, 12, active ? 600 : 400, active ? foreground : secondary);
            if (!textMask && (active || tab.Id == _tabReorderTarget))
                Fill(dc, new(label.Left, bounds.Bottom - Scale(2), label.Width, Scale(2)),
                    active ? palette.AccentText : palette.SecondaryText);
        }
    }

    private void DrawTabGrip(nint dc, Win32.Rect bounds, uint color)
    {
        int diameter = Math.Max(3, Scale(3));
        int pitch = Math.Max(diameter + 1, Scale(5));
        int x = bounds.Left + (bounds.Width - (pitch + diameter)) / 2;
        int y = bounds.Top + (bounds.Height - (2 * pitch + diameter)) / 2;
        nint brush = Win32.CreateSolidBrush(color);
        try
        {
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 2; column++)
                {
                    int left = x + column * pitch;
                    int top = y + row * pitch;
                    // Keep a solid center and trim only the corners at small sizes.
                    var middle = new Win32.Rect(left, top + 1, diameter, diameter - 2);
                    var upper = new Win32.Rect(left + 1, top, diameter - 2, 1);
                    var lower = new Win32.Rect(left + 1, top + diameter - 1, diameter - 2, 1);
                    Win32.FillRect(dc, in middle, brush);
                    Win32.FillRect(dc, in upper, brush);
                    Win32.FillRect(dc, in lower, brush);
                }
        }
        finally { Win32.DeleteObject(brush); }
    }
}
