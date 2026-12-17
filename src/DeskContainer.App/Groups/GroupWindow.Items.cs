using System.Numerics;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow
{
    private readonly record struct ItemOffset(Vector2 From, Vector2 To, bool Added = false);

    private readonly Dictionary<string, ItemOffset> _itemOffsets = new(StringComparer.OrdinalIgnoreCase);
    private GroupMotion _reflow = new(1), _press, _open;
    private string? _openItem;

    private string? ApplicationAt(Win32.Point screen)
    {
        if (ItemAt(screen) is not { } name ||
            !(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) ||
            _actions.DraggedDesktopNames?.Contains(name, StringComparer.OrdinalIgnoreCase) == true) return null;
        var point = ContentPoint(CardPoint(screen));
        var cell = _grid.CellAt(point, Client, _visibleMembers.Count, Scale);
        var icon = GroupItemGrid.IconBounds(cell, _grid.Layout.Geometry.IconSize, Scale);
        return InApplicationCenter(icon, point) ? name : null;
    }

    internal static bool InApplicationCenter(Win32.Rect icon, Win32.Point point)
    {
        int inset = (int)MathF.Round(icon.Width * 0.15f);
        return point.X >= icon.Left + inset && point.X < icon.Right - inset &&
            point.Y >= icon.Top + inset && point.Y < icon.Bottom - inset;
    }

    private string? ShowApplicationDrop(string? name)
    {
        if (name is not null)
        {
            if (_openItem != name) _open = new(0);
            _openItem = name;
        }
        _open.Retarget(name is null ? 0 : 1, GroupMotion.Feedback);
        ScheduleAnimation();
        Invalidate();
        return name is null ? null : _actions.FindVisual(name)?.DisplayName;
    }

    private string? _pressedItem, _previewItem;
    private bool ItemMotionActive => _reflow.IsMoving || _press.IsMoving || _open.IsMoving;
    private bool HasItemPose => ItemMotionActive || _openItem is not null || _pressedItem is not null || _previewItem is not null;

    private void SettleItemMotion()
    {
        _reflow.Settle();
        _press.Settle();
        _open.Settle();
        if (_open.Target == 0) _openItem = null;
        if (_previewItem is null) _itemOffsets.Clear();
        if (_press.Target == 0) _pressedItem = null;
        _foregroundHeight = -1;
    }

    private void AdvanceItemMotion(float seconds)
    {
        if (!ItemMotionActive) return;
        _press.Advance(seconds);
        _open.Advance(seconds);
        _reflow.Advance(seconds);
        if (!ItemMotionActive) SettleItemMotion();
        _foregroundHeight = -1;
    }

    internal static int PreviewIndex(int index, int source, int before)
    {
        if (source < 0) return index;
        if (index == source) return before > source ? before - 1 : before;
        if (index > source && index < before) return index - 1;
        if (index < source && index >= before) return index + 1;
        return index;
    }

    private void ReflowItems(IReadOnlyList<string> members)
    {
        if (IsCollapsed || _visibleMembers.Count == 0 || members.Count == 0)
        {
            _itemOffsets.Clear();
            return;
        }

        var oldGrid = _grid.Viewport(Client, _visibleMembers.Count, Scale);
        var grid = _grid.Viewport(Client, members.Count, Scale);
        var positions = new Dictionary<string, Vector2>(StringComparer.OrdinalIgnoreCase);
        for (int i = oldGrid.FirstIndex; i < oldGrid.EndIndex; i++)
        {
            string name = _visibleMembers[i];
            var cell = oldGrid.CellBounds(i);
            positions[name] = new Vector2(cell.Left, cell.Top) + CurrentOffset(name);
        }
        _itemOffsets.Clear();
        int source = -1, before = members.Count;
        if (_previewItem is not null)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(members[i], _previewItem)) source = i;
                if (StringComparer.OrdinalIgnoreCase.Equals(members[i], _insertBefore)) before = i;
            }
        }
        for (int i = grid.FirstIndex; i < grid.EndIndex; i++)
        {
            string name = members[i];
            var cell = grid.CellBounds(i);
            var target = grid.CellBounds(PreviewIndex(i, source, before));
            var origin = new Vector2(cell.Left, cell.Top);
            var from = positions.GetValueOrDefault(name, origin) - origin;
            var to = new Vector2(target.Left, target.Top) - origin;
            if (i == source) from = to;
            if (from != Vector2.Zero || to != Vector2.Zero) _itemOffsets[name] = new(from, to);
        }
        StartReflow(GroupMotion.Fast);
    }

    public void AnimateDrop(Win32.Point point, IReadOnlyList<string> names, bool merging = false)
    {
        if (IsCollapsed || names.Count == 0) return;
        var grid = _grid.Viewport(Client, _visibleMembers.Count, Scale);
        var local = ContentPoint(CardPoint(point));
        var added = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = grid.FirstIndex; i < grid.EndIndex; i++)
        {
            string name = _visibleMembers[i];
            if (!added.Contains(name)) continue;
            var cell = grid.CellBounds(i);
            var from = merging ? new Vector2(0, Scale(4)) :
                new Vector2(local.X - cell.Left - cell.Width / 2f, local.Y - cell.Top - _grid.Layout.Geometry.IconSize / 2f);
            _itemOffsets[name] = new(from, Vector2.Zero, true);
        }
        StartReflow(GroupMotion.Normal);
    }

    private void StartReflow(float duration)
    {
        if (_itemOffsets.Count == 0) return;
        _reflow = new(0);
        _reflow.Retarget(1, duration);
        _foregroundHeight = -1;
        if (!ScheduleAnimation()) Invalidate();
    }

    private Vector2 CurrentOffset(string name) => _itemOffsets.TryGetValue(name, out var offset)
        ? Vector2.Lerp(offset.From, offset.To, _reflow.Value) : Vector2.Zero;

    private GroupItemGrid.ItemPose ItemPresentation(string name)
    {
        bool pressed = StringComparer.OrdinalIgnoreCase.Equals(name, _pressedItem);
        bool preview = StringComparer.OrdinalIgnoreCase.Equals(name, _previewItem);
        uint highlight = 0;
        if (_itemOffsets.TryGetValue(name, out var offset) && offset.Added)
            highlight = ((uint)(40 * (1 - _reflow.Value)) << 24) | (_compositionFrame!.Accent(_light) & 0xFFFFFF);
        float scale = pressed ? 1 - 0.04f * _press.Value : 1;
        if (StringComparer.OrdinalIgnoreCase.Equals(name, _openItem))
        {
            scale += 0.08f * _open.Value;
            highlight = ((uint)(96 * _open.Value) << 24) | (_compositionFrame!.Accent(_light) & 0xFFFFFF);
        }
        return new(scale, CurrentOffset(name), preview ? 0f : 1, highlight);
    }
}
