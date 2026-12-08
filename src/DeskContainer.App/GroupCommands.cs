using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    public DesktopItemVisual? FindVisual(string name) => _catalog.Find(name);

    private Task RefreshItems(bool reload = false) =>
        _catalog.Refresh(_layout.Groups.SelectMany(group => VisibleMembers(group)), reload, _desktopIconSize);

    private async Task RestoreLayout()
    {
        RebuildGroups();
        await RefreshItems(reload: true);
        SetStatus("已恢复分组和组内网格。");
    }

    public void SaveGroupBounds(GroupWindow target) => RunOperation(() =>
    {
        try { SaveBounds(target, target.Bounds); }
        catch { target.SetBounds(BoundsFor(target.Group)); throw; }
        SetStatus("分组位置和尺寸已保存。");
        return Task.CompletedTask;
    });

    private void SaveBounds(GroupWindow target, Win32.Rect bounds)
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Group.Id);
        StoreBounds(group, bounds);
        var visibleBounds = BoundsFor(group);
        StoreBounds(group, visibleBounds);
        Commit(next);
        if (!target.Bounds.Equals(visibleBounds)) target.SetBounds(visibleBounds);
    }

    private Task CompactGroup(GroupWindow target)
    {
        var original = target.Bounds;
        var size = target.FitGrid(MonitorFor(target.Group).WorkArea);
        SaveBounds(target, new(original.Left, original.Top, size.X, size.Y));
        target.ResetGrid();
        SetStatus("分组已按组内网格收紧。");
        return Task.CompletedTask;
    }

    private Task SortGroup(GroupWindow target)
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Group.Id);
        group.Members = group.Members.OrderBy(name => FindVisual(name)?.DisplayName ?? Path.GetFileName(name),
            StringComparer.CurrentCultureIgnoreCase).ToList();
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
        return (group, root != 0 && root == _desktopRoot);
    }

    public void DropItem(GroupWindow source, string name, Win32.Point screenPoint)
    {
        if (!CanEdit || !VisibleMembers(source.Group).Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        var (destination, desktop) = FindItemDropTarget(screenPoint);
        if (desktop || destination is not null) RunOperation(() => MoveTakeoverIcon(name, destination, screenPoint));
    }

    public void OpenItem(string name) => OpenItem(name, properties: false);

    private void OpenItem(string name, bool properties) => RunOperation(async () =>
    {
        if ((_takeoverRequested || _takeoverRead is not null) && !TakeoverCanInteract) return;
        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(name, Handle, properties);
            return true;
        });
    }, allowReadOnly: true);

    private void RemoveGroup(GroupWindow target) => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        next.Groups.RemoveAll(group => group.Id == target.Group.Id);
        Commit(next);
        await RefreshItems();
        SetStatus("分组已移除，桌面项已保留。");
    });
}
