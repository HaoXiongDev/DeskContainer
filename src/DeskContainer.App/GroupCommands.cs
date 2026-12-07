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

    private void OpenLegacyFolder(string path) => RunOperation(async () =>
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("旧版分区目录已不存在。");
        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(path, Handle, properties: false);
            return true;
        });
    }, allowReadOnly: true);

    private void RestoreGroupItems(GroupWindow target, string[] currentPaths) => RunOperation(async () =>
    {
        var snapshot = LayoutStore.Copy(_layout);
        var result = await Task.Run(() => _mover.RestoreItems(snapshot, target.Group.Id, currentPaths));
        ApplyCommittedLayout(result.Layout);
        await RefreshItems();
        SetStatus(result.Summary, notify: result.HasIssues || result.HasRenames);
    });

    public bool CanDragItem(GroupWindow group, string name) =>
        CanEdit && (!group.Group.IsMovedItem(name) || !_mover.JournalReadOnly);

    public (GroupWindow? Group, bool Desktop) FindItemDropTarget(
        GroupWindow source, string name, Win32.Point screenPoint)
    {
        nint root = Win32.GetAncestor(Win32.WindowFromPoint(screenPoint), 2);
        var group = _groups.FirstOrDefault(target => target.Handle == root);
        if (group is not null && source.Group.IsMovedItem(name)) return default;
        return (group, root != 0 && root == _desktopRoot);
    }

    public void DropItem(GroupWindow source, string name, Win32.Point screenPoint)
    {
        if (!CanDragItem(source, name) ||
            !source.Group.Members.Contains(name, StringComparer.OrdinalIgnoreCase)) return;

        var (destination, desktop) = FindItemDropTarget(source, name, screenPoint);
        if (source.Group.IsMovedItem(name))
        {
            if (desktop) RestoreGroupItems(source, [name]);
            return;
        }
        if (desktop || destination is not null) RunOperation(() => MoveTakeoverIcon(name, destination, screenPoint));
    }

    private void UndoLastMoveIn(Guid? groupId = null) => RunOperation(async () =>
    {
        var snapshot = LayoutStore.Copy(_layout);
        var result = await Task.Run(() => _mover.UndoLastMoveIn(snapshot, groupId));
        ApplyCommittedLayout(result.Layout);
        await RefreshItems();
        SetStatus(result.Summary, notify: result.HasIssues || result.HasRenames);
    });

    private void RemoveOrRestoreSelected(GroupWindow target, string[] selectedMembers)
    {
        var movedPaths = selectedMembers.Where(target.Group.IsMovedItem).ToArray();
        var referencePaths = selectedMembers.Where(name => !target.Group.IsMovedItem(name)).ToArray();

        if (movedPaths.Length == 0)
        {
            RemoveSelected(target, referencePaths);
            return;
        }

        RunOperation(async () =>
        {
            var snapshot = LayoutStore.Copy(_layout);
            var result = await Task.Run(() => _mover.RestoreItems(snapshot, target.Group.Id, movedPaths));
            var finalLayout = result.Layout;

            if (referencePaths.Length > 0)
            {
                var next = LayoutStore.Copy(finalLayout);
                next.Groups.Single(group => group.Id == target.Group.Id)
                    .Members.RemoveAll(member => referencePaths.Contains(member, StringComparer.OrdinalIgnoreCase));
                _store.Save(next);
                finalLayout = next;
            }

            ApplyCommittedLayout(finalLayout);
            await RefreshItems();
            SetStatus(result.Summary, notify: result.HasIssues || result.HasRenames);
        });
    }

    private void ShowAttentionItems()
    {
        var entries = _mover.AttentionEntries;
        if (entries.Count == 0)
        {
            SetStatus("当前没有待处理的恢复记录。");
            return;
        }

        string details = string.Join(Environment.NewLine + Environment.NewLine,
            entries.Select((entry, index) =>
                $"{index + 1}. [{entry.Kind}] {entry.Issue}\n   源路径: {entry.SourcePath}\n   目标路径: {entry.TargetPath}"));
        Win32.MessageBox(Handle, details, "DeskContainer · 待处理恢复项", 0x30);
    }

    private void RetryRecovery() => RunOperation(async () =>
    {
        var snapshot = LayoutStore.Copy(_layout);
        var report = await Task.Run(() => _mover.RecoverOnStartup(snapshot));
        ApplyCommittedLayout(report.Layout);
        await RefreshItems();
        SetStatus(report.SummaryMessage ?? "已重新核对恢复记录，当前无待处理异常。", notify: report.NeedsAttention);
    }, allowReadOnly: true);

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
        bool hasZoneEntries = _mover.ResolveExistingZoneFolder(target.Group) is { } folder &&
                              Directory.EnumerateFileSystemEntries(folder)
                                  .Any(entry => !GroupStoragePaths.IsStagingArtifact(entry));

        if (target.Group.MovedItems.Count > 0 || hasZoneEntries)
        {
            var snapshot = LayoutStore.Copy(_layout);
            string[] movedPaths = target.Group.MovedItems.Select(item => item.CurrentPath).ToArray();
            var result = await Task.Run(() => _mover.RestoreItems(snapshot, target.Group.Id, movedPaths, removeGroupIfEmpty: true));
            ApplyCommittedLayout(result.Layout);
            await RefreshItems();
            SetStatus(
                result.GroupRemoved
                    ? result.Summary
                    : $"部分项目移回失败，已保留分组：{result.Summary}",
                notify: !result.GroupRemoved || result.HasIssues || result.HasRenames);
            return;
        }

        var next = LayoutStore.Copy(_layout);
        var removedGroup = next.Groups.FirstOrDefault(group => group.Id == target.Group.Id);
        next.Groups.RemoveAll(group => group.Id == target.Group.Id);
        Commit(next);
        if (removedGroup is not null) _mover.TryRecycleEmptyGroupFolder(removedGroup, out _);
        await RefreshItems();
        SetStatus("分组已移除，桌面项已保留。");
    });
}
