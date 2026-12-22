using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    public DesktopItemVisual? FindVisual(string name) => _catalog.Find(name);

    private async Task<bool> RefreshItems(bool reload = false, bool desktopFirstFrame = false)
    {
        var members = _layout.Groups.SelectMany(group => VisibleMembers(group));
        uint maxDpi = _monitors.Count == 0 ? 96 : _monitors.Max(monitor => monitor.Dpi);
        int iconPixels = GetItemGridMetrics(maxDpi).Geometry.IconSize;
        await _catalog.RefreshAtPixelSize(members, reload, iconPixels, showShortcutArrow: false, style: _appearance.IconStyle);
        if (_takeoverRead is { } read && !_looseIconsSuppressed)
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
        try { SaveBounds(target, target.ExpandedBounds); }
        catch { ArrangeGroups(); throw; }
        SetStatus("分组位置和尺寸已保存。");
        return Task.CompletedTask;
    }, invalidateGroups: false);

    private void SaveBounds(GroupWindow target, Win32.Rect bounds)
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Anchor.Id);
        StoreBounds(group, bounds);
        var visibleBounds = BoundsFor(group, target.Tabs);
        StoreBounds(group, visibleBounds);
        // Only placement changed. Keep the live tab and desktop visual trees intact.
        QueueLayoutSave(next);
        _placementReferences[group.Id] = MonitorFor(group);
        // Selecting a tab in another window can replace the model without rebinding this window.
        var liveGroup = _layout.Groups.Single(item => item.Id == group.Id);
        StoreBounds(liveGroup, visibleBounds);
        if (!ReferenceEquals(liveGroup, target.Anchor)) StoreBounds(target.Anchor, visibleBounds);
        if (!target.ExpandedBounds.Equals(visibleBounds)) target.SetBounds(visibleBounds);
        if (_overlayCandidate is not null || _stackFront is not null) RefreshGroupOverlap();

        void StoreBounds(DesktopGroup anchor, Win32.Rect rectangle)
        {
            var area = rectangle.ToLayout();
            var monitorPoint = target.CanCollapse ? new GridPoint(area.Center.X, area.Top) : area.Center;
            GroupPlacement.StoreBounds(anchor, area, _monitors, monitorPoint);
        }
    }

    private Task CompactGroup(GroupWindow target)
    {
        var original = target.ExpandedBounds;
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
            return _groups.FirstOrDefault(window => window.Handle == root && window.ContainsTabDropPoint(point));

        // The dragged window covers the pointer. Search its neighbors in native Z order.
        nint next = Win32.GetWindow(source.Handle, 2);
        for (int visited = 0; next != 0 && visited < 512; visited++, next = Win32.GetWindow(next, 2))
            if (_groups.FirstOrDefault(window => window.Handle == next && window.ContainsTabDropPoint(point)) is { } target)
                return target;
        return null;
    }

    public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds, Win32.Point pointer = default)
    {
        var candidates = new List<GroupWindow>(_groups.Count);
        var bounds = new List<LayoutRect>(_groups.Count);
        int currentIndex = -1;
        foreach (var candidate in _groups)
        {
            if (candidate == source || Win32.IsWindowVisible(candidate.Handle) == 0) continue;
            if (candidate == source.CurrentMergeTarget) currentIndex = candidates.Count;
            candidates.Add(candidate);
            bounds.Add(candidate.RestingBounds.ToLayout());
        }
        if (candidates.Count == 0) return null;
        uint dpi = Win32.GetDpiForWindow(source.Handle);
        int seamMargin = LayoutScale.ToPixels(12, dpi == 0 ? 96u : dpi);
        int selected = GroupTabs.SelectWindowMergeTargetIndex(bounds, proposedBounds.ToLayout(),
            pointer.ToLayout(), currentIndex, seamMargin);
        return selected >= 0 ? candidates[selected] : null;
    }

    public bool MergeGroups(GroupWindow source, GroupWindow target, Win32.Point dropPoint = default)
    {
        if (!CanEdit || !_groups.Contains(source) || !_groups.Contains(target)) return false;
        Guid targetAnchorId = target.Anchor.Id;
        var addedMembers = VisibleMembers(source.Group).ToList();
        RunOperation(() =>
        {
            var next = LayoutStore.Copy(_layout);
            if (GroupTabs.Merge(next, source.Anchor.Id, target.Anchor.Id))
            {
                Commit(next);
                var targetWindow = _groups.FirstOrDefault(group => group.Anchor.Id == targetAnchorId);
                targetWindow?.AnimateDrop(dropPoint, addedMembers, merging: true);
                SetStatus("分区已合并为标签。");
            }
            return Task.CompletedTask;
        });
        return !_groups.Contains(source);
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
                FlushPendingLayoutSave();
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
            if (source.ContainsTabDropPoint(point))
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

    public void OpenItem(GroupWindow source, string name) => OpenItems([name], source.Handle, allowReadOnly: true);

    private void OpenItems(string[] names, nint owner, bool allowReadOnly = false) => RunOperation(() =>
    {
        if ((_takeoverRequested || _takeoverRead is not null) && !TakeoverCanInteract) return Task.CompletedTask;

        // Shell launch UI belongs to the foreground window that received the input.
        if (Win32.GetForegroundWindow() != owner) Win32.SetForegroundWindow(owner);
        if (_takeoverRead is { } read)
        {
            using var session = OpenCurrentDesktop(read.View);
            foreach (string name in names)
                if (read.Items.TryGetValue(name, out var item))
                    DesktopShellItem.Invoke(name, item.AbsoluteIdList, owner, properties: false);
        }
        else
        {
            foreach (string name in names) DesktopShellItem.Invoke(name, owner, properties: false);
        }
        return Task.CompletedTask;
    }, allowReadOnly: allowReadOnly);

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
