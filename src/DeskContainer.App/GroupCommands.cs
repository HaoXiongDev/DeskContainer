using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    public DesktopItemVisual? FindVisual(string name) => _catalog.Find(name);

    private Task RefreshItems(bool reload = false) =>
        _catalog.Refresh(_layout.Groups.SelectMany(group => group.Members), reload);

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
        var target = _layout.Groups.FirstOrDefault(group => group.Id == targetId);
        if (target is null) return;

        if (target.MoveShortcutsOnDrop)
        {
            var snapshot = LayoutStore.Copy(_layout);
            var result = await Task.Run(() => _mover.MoveIntoGroup(snapshot, targetId, paths));
            ApplyCommittedLayout(result.Layout);
            await RefreshItems();
            SetStatus(result.Summary, notify: result.HasIssues || result.HasRenames);
            return;
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] allowed = GroupStoragePaths.FilterOutSystemDesktopIcons(paths, userProfile, out int blockedSystemCount);
        if (allowed.Length == 0)
            throw new InvalidOperationException("系统图标不支持加入分组。");

        var dropped = allowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = await _shell.Invoke(session => session.ReadSnapshot().Items
            .Where(item => dropped.Contains(item.ParsingName)).Select(item => item.ParsingName).ToArray());
        if (names.Length != dropped.Count)
            throw new InvalidOperationException("请拖入当前桌面已有的文件、文件夹或快捷方式。");
        if (names.Length > 0)
        {
            await AddMembers(targetId, names);
            if (blockedSystemCount > 0)
                SetStatus($"已加入 {names.Length} 项（已拦截 {blockedSystemCount} 个系统图标）。", notify: true);
        }
    });

    private void ToggleMoveShortcutsOnDrop(GroupWindow target) => RunOperation(() =>
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(item => item.Id == target.Group.Id);
        group.MoveShortcutsOnDrop = !group.MoveShortcutsOnDrop;
        Commit(next);
        SetStatus(group.MoveShortcutsOnDrop
            ? $"已开启“{group.Title}”的拖放移入文件/文件夹。"
            : $"已关闭“{group.Title}”的拖放移入文件/文件夹（已移入项仍保留，可按项移回桌面）。");
        return Task.CompletedTask;
    });

    private void OpenGroupFolder(GroupWindow target) => RunOperation(async () =>
    {
        string folder;
        if (string.IsNullOrWhiteSpace(target.Group.FolderPath))
        {
            var next = LayoutStore.Copy(_layout);
            var group = next.Groups.Single(item => item.Id == target.Group.Id);
            folder = _mover.EnsureGroupFolder(group, next);
            if (!ReadOnly) Commit(next);
        }
        else
        {
            folder = _mover.EnsureGroupFolder(target.Group, _layout);
        }

        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(folder, Handle, properties: false);
            return true;
        });
    }, allowReadOnly: true);

    private void OpenStorageRoot() => RunOperation(async () =>
    {
        Directory.CreateDirectory(_mover.StorageRoot);
        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(_mover.StorageRoot, Handle, properties: false);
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

    private void UndoLastMoveIn(Guid? groupId = null) => RunOperation(async () =>
    {
        var snapshot = LayoutStore.Copy(_layout);
        var result = await Task.Run(() => _mover.UndoLastMoveIn(snapshot, groupId));
        ApplyCommittedLayout(result.Layout);
        await RefreshItems();
        SetStatus(result.Summary, notify: result.HasIssues || result.HasRenames);
    });

    private void TransferMovedItem(GroupWindow source, GroupWindow destination, string currentPath) => RunOperation(async () =>
    {
        var snapshot = LayoutStore.Copy(_layout);
        var result = await Task.Run(() => _mover.TransferMovedItems(snapshot, source.Group.Id, destination.Group.Id, [currentPath]));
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
        await _shell.Invoke(() =>
        {
            DesktopShellItem.Invoke(name, Handle, properties);
            return true;
        });
    }, allowReadOnly: true);

    private void RemoveGroup(GroupWindow target) => RunOperation(async () =>
    {
        bool hasZoneEntries = !string.IsNullOrWhiteSpace(target.Group.FolderPath) &&
                              Directory.Exists(target.Group.FolderPath) &&
                              Directory.EnumerateFileSystemEntries(target.Group.FolderPath)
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
