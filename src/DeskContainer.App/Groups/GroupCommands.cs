using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    public DesktopItemVisual? FindVisual(string name) => _catalog.Find(name);

    private async Task<bool> RefreshItems(bool reload = false, bool desktopFirstFrame = false)
    {
        var members = _layout.Groups.SelectMany(group => VisibleMembers(group));
        await _catalog.Refresh(members, reload, _desktopIconSize, showShortcutArrow: !_fullDesktop);
        if (_fullDesktop && _takeoverRead is { } read && !_looseIconsSuppressed)
        {
            var cells = BuildDesktopCells(_layout, read);
            await RefreshLooseVisuals(cells, reload);
            if (desktopFirstFrame || _desktopLayers.Count != 0) return RenderDesktopLayers(cells);
        }
        return true;
    }

    private async Task RestoreLayout()
    {
        RebuildGroups();
        await RefreshItems(reload: true);
        SetStatus("已恢复分组和组内网格。");
    }

    public void SaveGroupBounds(GroupWindow target) => RunOperation(() =>
    {
        try { SaveBounds(target, target.Bounds); }
        catch { target.SetBounds(BoundsFor(target.Anchor, target.Tabs)); throw; }
        SetStatus("分组位置和尺寸已保存。");
        return Task.CompletedTask;
    });

    private void SaveBounds(GroupWindow target, Win32.Rect bounds)
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Anchor.Id);
        GroupPlacement.StoreBounds(group, bounds.ToLayout(), _monitors);
        var visibleBounds = BoundsFor(group, target.Tabs);
        GroupPlacement.StoreBounds(group, visibleBounds.ToLayout(), _monitors);
        Commit(next);
        if (!target.Bounds.Equals(visibleBounds)) target.SetBounds(visibleBounds);
    }

    private Task CompactGroup(GroupWindow target)
    {
        var original = target.Bounds;
        var size = target.FitGrid(MonitorFor(target.Anchor).WorkArea.ToWin32());
        SaveBounds(target, new(original.Left, original.Top, size.X, size.Y));
        target.ResetGrid();
        SetStatus("分组已按组内网格收紧。");
        return Task.CompletedTask;
    }

    private Task SortGroup(GroupWindow target)
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Group.Id);
        DesktopTakeoverLayout.SortMembers(group, name => FindVisual(name)?.DisplayName);
        Commit(next);
        target.ResetGrid();
        SetStatus("已按名称排列组内图标。");
        return Task.CompletedTask;
    }

    public void AddDroppedFiles(Guid targetId, string[] paths) => RunOperation(async () =>
    {
        if (_layout.Groups.Any(group => group.Id == targetId)) await AddMembers(targetId, paths);
    });

    public (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint)
    {
        nint root = Win32.GetAncestor(Win32.WindowFromPoint(screenPoint), 2);
        var group = _groups.FirstOrDefault(target => target.Handle == root);
        return (group, root != 0 && (root == _desktopRoot || _desktopLayers.Any(layer => layer.Handle == root)));
    }

    public GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point)
    {
        nint root = Win32.GetAncestor(Win32.WindowFromPoint(point), 2);
        if (root != source.Handle)
            return _groups.FirstOrDefault(window => window.Handle == root && window.IsMergeHeader(point));

        // The dragged window covers the pointer. Search its neighbors in native Z order.
        nint next = Win32.GetWindow(source.Handle, 2);
        for (int visited = 0; next != 0 && visited < 512; visited++, next = Win32.GetWindow(next, 2))
            if (_groups.FirstOrDefault(window => window.Handle == next && window.Bounds.ToLayout().Contains(point.ToLayout())) is { } target)
                return target.IsMergeHeader(point) ? target : null;
        return null;
    }

    public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds)
    {
        var proposed = proposedBounds.ToLayout();
        GroupWindow? best = null;
        double bestOverlap = 0;
        foreach (var candidate in _groups)
        {
            if (candidate == source || Win32.IsWindowVisible(candidate.Handle) == 0) continue;
            double overlap = GroupTabs.MergeOverlap(proposed, candidate.Bounds.ToLayout());
            if (overlap < GroupTabs.MergeThreshold || overlap <= bestOverlap) continue;
            best = candidate;
            bestOverlap = overlap;
        }
        return best;
    }

    public void MergeGroups(GroupWindow source, GroupWindow target)
    {
        if (!CanEdit) return;
        RunOperation(() =>
        {
            var next = LayoutStore.Copy(_layout);
            if (GroupTabs.Merge(next, source.Anchor.Id, target.Anchor.Id))
            {
                Commit(next);
                SetStatus("分区已合并为标签。");
            }
            return Task.CompletedTask;
        });
    }

    public void SelectTab(GroupWindow window, Guid tabId)
    {
        if (window.Group.Id == tabId || !_groups.Contains(window)) return;
        if (ReadOnly || _resetShell)
        {
            window.ShowTab(tabId);
            return;
        }
        RunOperation(() =>
        {
            var next = LayoutStore.Copy(_layout);
            if (GroupTabs.Select(next, tabId))
            {
                _store.Save(next);
                _layout = next;
                window.UpdateLayout(GroupTabs.Windows(next).Single(item => item.Anchor.Id == window.Anchor.Id));
            }
            return Task.CompletedTask;
        });
    }

    public void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds)
    {
        if (!CanEdit) return;
        RunOperation(() =>
        {
            var next = LayoutStore.Copy(_layout);
            if (source.Bounds.ToLayout().Contains(point.ToLayout()))
            {
                if (source.TabAtScreen(point) is { } targetId && GroupTabs.Reorder(next, tabId, targetId))
                    Commit(next);
                return Task.CompletedTask;
            }
            if (!GroupTabs.Detach(next, tabId)) return Task.CompletedTask;
            if (FindMergeTarget(source, point) is { } target)
                GroupTabs.Merge(next, tabId, target.Anchor.Id);
            else
            {
                var detached = next.Groups.Single(group => group.Id == tabId);
                GroupPlacement.StoreBounds(detached, detachedBounds.ToLayout(), _monitors);
                GroupPlacement.StoreBounds(detached, BoundsFor(detached).ToLayout(), _monitors);
            }
            Commit(next);
            return Task.CompletedTask;
        });
    }

    public void DropItem(GroupWindow source, string name, Win32.Point screenPoint)
    {
        if (!CanEdit || !VisibleMembers(source.Group).Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        var (destination, desktop) = FindItemDropTarget(screenPoint);
        if (desktop || destination is not null) RunOperation(() => MoveTakeoverIcon(name, destination, screenPoint));
    }

    public void OpenItem(string name) => RunOperation(async () =>
    {
        if ((_takeoverRequested || _takeoverRead is not null) && !TakeoverCanInteract) return;
        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(name, Handle, properties: false);
            return true;
        });
    }, allowReadOnly: true);

    private void RemoveGroup(GroupWindow target) => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        GroupTabs.Detach(next, target.Group.Id);
        next.Groups.RemoveAll(group => group.Id == target.Group.Id);
        Commit(next);
        await RefreshItems();
        SetStatus("分组已移除，桌面项已保留。");
    });
}
