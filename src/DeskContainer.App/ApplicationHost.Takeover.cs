using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private sealed record TakeoverRead(DesktopIconViewState View, Dictionary<string, TakeoverDesktopItem> Items,
        HashSet<string> Stored, bool Complete);

    private TakeoverRead? _takeoverRead;
    private DesktopTakeoverWatch? _takeoverWatch;
    private bool _takeoverRequested, _takeoverActive;
    private long _nextTakeoverRead;
    private int _takeoverGeneration;
    private HashSet<string> _previousMissing = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _dismissedMissing;
    private string DismissedMissingPath => Path.Combine(_store.DataDirectory, "desktop-missing.txt");

    private bool TakeoverCanInteract => _takeoverActive && _takeoverWatch is { HasExited: false } &&
        _takeoverRead is { } read && Win32.IsWindow(read.View.IconWindow) != 0;

    public IReadOnlyList<string> VisibleMembers(DesktopGroup group) => _takeoverRead is { } read
        ? group.Members.Where(name => MemberExists(group, name, read)).ToArray()
        : group.Members;

    private bool MemberExists(DesktopGroup group, string name, TakeoverRead read)
    {
        if (group.IsMovedItem(name)) return read.Stored.Contains(name);
        if (!read.Items.TryGetValue(name, out var item)) return false;
        return DesktopTakeoverLayout.Find(_layout, name) is not { } stored || DesktopTakeoverLayout.SameIdentity(stored, item);
    }

    private Task<TakeoverRead> ReadTakeover()
    {
        var moved = _layout.Groups.SelectMany(group => group.MovedItems).Select(item => item.CurrentPath).ToArray();
        return _shell.Invoke(session =>
        {
            if (session.ReadIconViewState() is not { } before)
                throw new InvalidOperationException("Explorer 桌面图标视图尚未就绪。");
            var snapshot = session.ReadSnapshot();
            var items = new Dictionary<string, TakeoverDesktopItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in snapshot.Items)
            {
                string name = item.ParsingName;
                Win32.Point? position = null;
                if (item.X is int x && item.Y is int y)
                {
                    try { position = DesktopCoordinates.ViewToScreen(before.ViewWindow, new(x, y)); }
                    catch (InvalidOperationException) { }
                }
                DesktopIconIdentity? identity = Path.IsPathFullyQualified(name) &&
                    DesktopStorage.TryReadFileId(name, out uint volume, out ulong index) && index != 0 ? new(volume, index) : null;
                items.TryAdd(name, new(name, position, identity));
            }
            var stored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool complete = snapshot.Failures.All(failure => failure.ParsingName is not null);
            foreach (string path in moved)
            {
                try { File.GetAttributes(path); stored.Add(path); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { complete = false; }
            }
            if (session.ReadIconViewState() is not { } after || !SameView(before, after))
                throw new InvalidOperationException("Explorer 桌面视图已更换，请等待重新连接。");
            return new TakeoverRead(after, items, stored, complete);
        });
    }

    private static bool SameView(DesktopIconViewState left, DesktopIconViewState right) =>
        left.ViewWindow == right.ViewWindow && left.IconWindow == right.IconWindow && left.SessionId == right.SessionId &&
        left.ExplorerProcessId == right.ExplorerProcessId && left.ExplorerStartTimeUtc == right.ExplorerStartTimeUtc;

    private void ReconnectDesktop() => RunOperation(async () =>
    {
        await _shell.Reset();
        await ConnectShell();
        await RefreshTakeover();
        if (_takeoverActive) SetStatus("已连接桌面，分组图标已刷新。");
    });

    private void PauseTakeover()
    {
        if (!_takeoverRequested && _takeoverRead is null) return;
        _takeoverActive = false;
        _takeoverGeneration++;
        _nextTakeoverRead = 0;
        _previousMissing.Clear();
        foreach (var group in _groups) group.CancelManipulation();
    }

    private async Task ReleaseTakeoverWatch()
    {
        if (_takeoverWatch is not { } watch) return;
        bool restored = await watch.Stop();
        if (!watch.HasExited) throw new InvalidOperationException("正在等待桌面图标恢复进程，请稍后重试。");
        _takeoverWatch = null;
        watch.Dispose();
        if (!restored)
        {
            bool recovered = await _shell.Invoke(session => session.ReadIconViewState() is { } view &&
                DesktopTakeoverWatch.RecoverPending(view));
            if (!recovered) throw new InvalidOperationException("Explorer 尚未恢复，桌面图标恢复记录已保留。");
        }
    }

    private async Task StopTakeover()
    {
        PauseTakeover();
        _takeoverRequested = false;
        try { await ReleaseTakeoverWatch(); }
        finally
        {
            if (_takeoverWatch is null)
            {
                _takeoverRead = null;
                foreach (var group in _groups) group.RefreshMembers();
            }
        }
    }

    private void TickTakeover()
    {
        if (!_takeoverRequested || _closing) return;
        if (_takeoverActive && (_takeoverWatch is null || _takeoverWatch.HasExited ||
            _takeoverRead is { } read && Win32.IsWindow(read.View.IconWindow) == 0))
        {
            PauseTakeover();
            _resetShell = true;
        }
        if (Busy || _menuOpen || _resetShell || Environment.TickCount64 < _nextTakeoverRead) return;
        _nextTakeoverRead = Environment.TickCount64 + 3000;
        RunOperation(async () =>
        {
            try { await RefreshTakeover(); }
            catch (Exception error)
            {
                try { await StopTakeover(); }
                finally { SetStatus("桌面接管已暂停，正在将图标交还 Explorer。", notify: true, exception: error); }
            }
        }, allowReadOnly: true);
    }

    private async Task RefreshTakeover()
    {
        if (!_takeoverRequested) return;
        int generation = _takeoverGeneration;
        var read = await ReadTakeover();
        if (generation != _takeoverGeneration || _closing) return;
        if (!read.Complete) return;

        var previous = _takeoverRead;
        bool changedView = previous is null || !SameView(read.View, previous.View);
        if (changedView || _takeoverWatch is { HasExited: true })
        {
            _takeoverActive = false;
            await ReleaseTakeoverWatch();
            if (generation != _takeoverGeneration || _closing) return;
        }
        var next = LayoutStore.Copy(_layout);
        bool changed = ApplyTakeoverRenames(next, read);
        bool refreshScene = !_takeoverActive || changed || changedView || previous is null || !SameItems(previous, read);
        if (changed) _store.Save(next);
        _renames.Clear();
        _takeoverRead = read;
        if (changed) ApplyCommittedLayout(next);
        if (refreshScene)
        {
            foreach (var group in _groups) group.RefreshMembers();
            await RefreshItems();
            if (generation != _takeoverGeneration || _closing) return;
        }

        _desktopRoot = Win32.GetAncestor(read.View.ViewWindow, 2);
        PlaceGroupsAboveDesktop();
        if (refreshScene) foreach (var group in _groups) Win32.UpdateWindow(group.Handle);
        if (_takeoverWatch is null) _takeoverWatch = await DesktopTakeoverWatch.Start(read.View, _store.DataDirectory);
        if (generation != _takeoverGeneration || _closing) return;
        _takeoverActive = true;
        _nextTakeoverRead = Environment.TickCount64 + 3000;
        await ReviewMissing(read, force: false);
    }

    private static bool SameItems(TakeoverRead left, TakeoverRead right) => left.Stored.SetEquals(right.Stored) &&
        left.Items.Count == right.Items.Count && left.Items.All(pair => right.Items.TryGetValue(pair.Key, out var item) &&
            item.Identity == pair.Value.Identity);

    private bool ApplyTakeoverRenames(DesktopLayout next, TakeoverRead read)
    {
        bool changed = false;
        foreach (var (oldName, newName) in _renames)
        {
            if (!read.Items.TryGetValue(newName, out var item) ||
                read.Items.ContainsKey(oldName) && !StringComparer.OrdinalIgnoreCase.Equals(oldName, newName)) continue;
            var existing = DesktopTakeoverLayout.Find(next, oldName);
            if (existing is not null && !DesktopTakeoverLayout.SameIdentity(existing, item)) continue;
            var destination = DesktopTakeoverLayout.Find(next, newName);
            if (destination is not null && destination != existing) continue;
            if (next.Groups.Any(group => group.Members.Contains(newName, StringComparer.OrdinalIgnoreCase) &&
                !StringComparer.OrdinalIgnoreCase.Equals(oldName, newName))) continue;
            if (existing is not null)
            {
                next.DesktopIcons.Remove(existing);
                DesktopTakeoverLayout.Put(next, existing with { ParsingName = newName, Identity = item.Identity ?? existing.Identity });
                changed = true;
            }
            foreach (var group in next.Groups)
                for (int index = 0; index < group.Members.Count; index++)
                    if (!group.IsMovedItem(oldName) && StringComparer.OrdinalIgnoreCase.Equals(group.Members[index], oldName))
                    {
                        group.Members[index] = newName;
                        changed = true;
                    }
        }
        return changed;
    }

    private DesktopIconPlacement InitialPlacement(TakeoverDesktopItem item)
    {
        var point = item.Position ?? default;
        var monitor = _monitors.FirstOrDefault(m => point.X >= m.WorkArea.Left && point.X < m.WorkArea.Right &&
            point.Y >= m.WorkArea.Top && point.Y < m.WorkArea.Bottom) ?? _monitors.FirstOrDefault(m => m.Primary) ?? _monitors[0];
        return new(item.Name, monitor.Id, (point.X - monitor.WorkArea.Left) * 96d / monitor.Dpi,
            (point.Y - monitor.WorkArea.Top) * 96d / monitor.Dpi, item.Identity);
    }

    private Task MoveTakeoverIcon(string name, GroupWindow? target, Win32.Point point)
    {
        string? before = target?.MemberAt(point);
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.FirstOrDefault(group => group.Id == target?.Group.Id);
        if (group is not null && string.Equals(before, name, StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;
        foreach (var source in next.Groups) source.Members.RemoveAll(member => StringComparer.OrdinalIgnoreCase.Equals(member, name));
        if (group is not null)
        {
            int index = before is null ? -1 : group.Members.FindIndex(member => StringComparer.OrdinalIgnoreCase.Equals(member, before));
            group.Members.Insert(index < 0 ? group.Members.Count : index, name);
        }
        Commit(next);
        return Task.CompletedTask;
    }

    private Dictionary<string, string> Missing(TakeoverRead read)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _layout.Groups)
            foreach (string name in group.Members)
                if (!MemberExists(group, name, read))
                    result[name] = group.IsMovedItem(name) ? $"{group.Title} · 分区：{group.FolderPath}" : group.Title;
        return result;
    }

    private async Task ReviewMissing(TakeoverRead read, bool force)
    {
        if (!_takeoverActive || !read.Complete) return;
        var missing = Missing(read);
        _dismissedMissing ??= File.Exists(DismissedMissingPath)
            ? File.ReadAllLines(DismissedMissingPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);
        if (_dismissedMissing.RemoveWhere(name => !missing.ContainsKey(name)) > 0) SaveDismissedMissing();
        var confirmed = missing.Where(pair => (force || _previousMissing.Contains(pair.Key)) &&
            (force || !_dismissedMissing.Contains(pair.Key))).ToArray();
        _previousMissing = missing.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (confirmed.Length == 0)
        {
            if (force) SetStatus("当前布局没有未找到的图标。", notify: true);
            return;
        }
        int generation = _takeoverGeneration;
        string list = string.Join("\n", confirmed.Select(pair => $"{Path.GetFileName(pair.Key)} · {pair.Value}"));
        bool removeConfirmed = TaskDialogs.Confirm("DeskContainer · 未找到的图标",
            $"有 {confirmed.Length} 个布局项目在对应桌面或分区未找到。",
            "保留的项目重新出现时，会回到原分组或位置。", list, "保留记录", "从布局移除");
        if (!_takeoverActive || _closing || generation != _takeoverGeneration) return;
        if (!removeConfirmed)
        {
            _dismissedMissing.UnionWith(confirmed.Select(pair => pair.Key));
            SaveDismissedMissing();
            return;
        }

        var latest = await ReadTakeover();
        if (!_takeoverActive || generation != _takeoverGeneration || !latest.Complete || !SameView(read.View, latest.View)) return;
        var stillMissing = Missing(latest);
        var remove = confirmed.Select(pair => pair.Key).Where(stillMissing.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (remove.Count == 0) return;
        var next = LayoutStore.Copy(_layout);
        foreach (var group in next.Groups)
        {
            group.Members.RemoveAll(remove.Contains);
            group.MovedItems.RemoveAll(item => remove.Contains(item.CurrentPath));
        }
        next.DesktopIcons.RemoveAll(item => remove.Contains(item.ParsingName));
        Commit(next);
        await RefreshItems();
    }

    private void SaveDismissedMissing()
    {
        Directory.CreateDirectory(_store.DataDirectory);
        string temporary = DismissedMissingPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, _dismissedMissing!);
            File.Move(temporary, DismissedMissingPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
