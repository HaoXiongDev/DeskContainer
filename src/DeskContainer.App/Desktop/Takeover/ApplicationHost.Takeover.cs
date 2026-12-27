using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private sealed record TakeoverDesktopItem(string Name, GridPoint? Position, DesktopIconIdentity? Identity, ReadOnlyMemory<byte> DesktopIdList, ReadOnlyMemory<byte> AbsoluteIdList);

    private sealed record TakeoverRead(DesktopIconViewState View, Dictionary<string, TakeoverDesktopItem> Items,
        bool Complete, DesktopViewMetrics? Metrics, bool NativeSnapToGrid = false, bool NativeAutoArrange = false,
        IReadOnlyList<LayoutRect>? ItemBounds = null);

    private TakeoverRead? _takeoverRead;
    private DesktopTakeoverWatch? _takeoverWatch;
    private DesktopTakeoverWatch? _startingTakeoverWatch;
    private bool _takeoverRequested, _takeoverActive;
    private bool _looseIconsSuppressed;
    private HashSet<string> _changedDesktopItems = new(DesktopNames);
    private bool _desktopNeedsFullRead;
    private long _nextTakeoverRead;
    private long _nextShellConnect;
    private long _ignoreGenericRefreshUntil;
    private int _shellRetryDelay;
    private int _takeoverGeneration;
    private readonly MissingIconNotices _missingNotices = new();
    private HashSet<string>? _dismissedMissing;
    private string DismissedMissingPath => Path.Combine(_store.DataDirectory, "desktop-missing.txt");

    private bool TakeoverCanInteract => _takeoverActive && _takeoverWatch is { HasExited: false } &&
        _takeoverRead is { } read && Win32.IsWindow(read.View.IconWindow) != 0;

    public IReadOnlyList<string> VisibleMembers(DesktopGroup group) =>
        DesktopTakeoverLayout.ReferenceMembers(group)
            .Where(name => _takeoverRead is not { } read || MemberExists(name, read)).ToArray();

    private bool MemberExists(string name, TakeoverRead read)
    {
        if (!read.Items.TryGetValue(name, out var item)) return false;
        return DesktopTakeoverLayout.Find(_layout, name) is not { } stored || DesktopTakeoverLayout.SameIdentity(stored, item.Identity);
    }

    private Task<TakeoverRead> ReadTakeover(IReadOnlySet<string>? changed = null)
    {
        var previous = changed is not null ? _takeoverRead : null;
        return _shell.Invoke(session =>
        {
            if (session.ReadIconViewState() is not { } before)
                throw new InvalidOperationException("Explorer 桌面图标视图尚未就绪。");
            var snapshot = session.ReadSnapshot();
            var items = new Dictionary<string, TakeoverDesktopItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in snapshot.Items)
            {
                string name = item.ParsingName;
                GridPoint? position = null;
                if (item.X is int x && item.Y is int y)
                {
                    try { position = DesktopCoordinates.ViewToScreen(before.ViewWindow, new(x, y)).ToLayout(); }
                    catch (InvalidOperationException) { }
                }
                DesktopIconIdentity? identity;
                if (changed is not null && previous is not null && SameView(previous.View, before) && !changed.Contains(name) &&
                    previous.Items.TryGetValue(name, out var known))
                    identity = known.Identity;
                else
                    identity = Path.IsPathFullyQualified(name) && DesktopStorage.TryReadFileId(name, out uint volume,
                        out ulong index) && index != 0 ? new(volume, index) : null;
                items.TryAdd(name, new(name, position, identity, item.DesktopIdList, item.AbsoluteIdList));
            }
            bool complete = snapshot.Failures.All(failure => failure.ParsingName is not null);
            var metrics = session.ReadDesktopViewMetrics(before, snapshot.View);
            var itemBounds = session.ReadDesktopIconBounds(before).Select(rect => rect.ToLayout()).ToArray();
            if (session.ReadIconViewState() is not { } after || !SameView(before, after))
                throw new InvalidOperationException("Explorer 桌面视图已更换，请等待重新连接。");
            return new TakeoverRead(after, items, complete, metrics, snapshot.View.SnapToGridEnabled, snapshot.View.AutoArrangeEnabled, itemBounds);
        });
    }

    private static bool SameView(DesktopIconViewState left, DesktopIconViewState right) =>
        left.ViewWindow == right.ViewWindow && left.IconWindow == right.IconWindow && left.SessionId == right.SessionId &&
        left.ExplorerProcessId == right.ExplorerProcessId && left.ExplorerStartTimeUtc == right.ExplorerStartTimeUtc;

    private void ReconnectDesktop()
    {
        _resetShell = true;
        _nextShellConnect = 0;
        TryConnectDesktop();
    }

    private void TryConnectDesktop()
    {
        if (!_resetShell || Busy || _menuOpen || _closeRequested || _closing || Environment.TickCount64 < _nextShellConnect) return;
        _resetShell = false;
        RunOperation(ConnectDesktop, notifyErrors: false, allowReadOnly: true);
    }

    private async Task ConnectDesktop()
    {
        PauseTakeover();
        try
        {
            await _shell.Reset();
            await ConnectShell();
            if (_resetShell || _closing) return;
            if (_takeoverRequested)
            {
                await RefreshTakeover();
                if (_resetShell || _closing) return;
                if (!_takeoverActive)
                {
                    RetryDesktopConnection();
                    return;
                }
            }
            else await RefreshItems(reload: true);
        }
        catch (Exception error) when (!_closing && (error is DesktopShellException or InvalidOperationException))
        {
            if (!_resetShell) await SuspendTakeoverAndRetry(error);
            return;
        }
        _shellRetryDelay = 0;
        _nextShellConnect = 0;
        SetStatus(_store.Notice ?? (_takeoverActive ? "已接管桌面图标。" :
            _groups.Count == 0 ? "右键托盘图标创建分组。" : "分组已加载。"));
    }

    private void RetryDesktopConnection(Exception? error = null)
    {
        if (_shellRetryDelay == 0)
        {
            SetStatus("正在等待 Explorer 桌面就绪。");
            if (error is not null) AppLog.Write("WARN", "桌面连接暂未就绪，将自动重试。", error);
        }
        _shellRetryDelay = _shellRetryDelay == 0 ? 1000 : Math.Min(_shellRetryDelay * 2, 30_000);
        _nextShellConnect = Environment.TickCount64 + _shellRetryDelay;
        _resetShell = true;
    }

    private void PauseTakeover()
    {
        if (!_takeoverRequested && _takeoverRead is null) return;
        _takeoverActive = false;
        CancelDesktopGesture(cancelMarquee: true);
        _takeoverGeneration++;
        _nextTakeoverRead = 0;
        _missingNotices.Reset();
        foreach (var group in _groups) group.CancelManipulation();
    }

    private async Task SuspendTakeoverAndRetry(Exception? error = null)
    {
        PauseTakeover();
        foreach (var layer in _desktopLayers) layer.Hide();
        try { await ReleaseTakeoverWatch(); }
        catch (Exception recoveryError) when (recoveryError is DesktopShellException or InvalidOperationException)
        {
            AppLog.Write("WARN", "暂时无法确认 Explorer 图标恢复。", recoveryError);
        }
        if (!_closing && !_closeRequested) RetryDesktopConnection(error);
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
                ClearDesktopLayers();
                foreach (var group in _groups) group.RefreshMembers();
            }
        }
    }

    private void TickTakeover(bool fromNotification = false)
    {
        if (!_takeoverRequested || _closing || _closeRequested) return;
        if (_takeoverActive && _takeoverWatch?.Maintain() != true)
        {
            PauseTakeover();
            if (_takeoverWatch is { HasExited: true } stopped)
            {
                stopped.RecoverAfterExit();
                RetryDesktopConnection(new InvalidOperationException("桌面图标守护进程意外退出。"));
            }
            foreach (var layer in _desktopLayers) layer.Hide();
            _resetShell = true;
        }
        if (Busy || _menuOpen || _resetShell || Environment.TickCount64 < _nextTakeoverRead) return;
        _nextTakeoverRead = Environment.TickCount64 + 30_000;
        var changed = fromNotification && !_desktopNeedsFullRead && _changedDesktopItems.Count != 0 ? _changedDesktopItems : null;
        _changedDesktopItems = new(DesktopNames);
        _desktopNeedsFullRead = false;
        RunOperation(async () =>
        {
            try { await RefreshTakeover(changedItems: changed); }
            catch (Exception error) when (error is DesktopShellException or InvalidOperationException)
            {
                await SuspendTakeoverAndRetry(error);
            }
            catch (Exception error)
            {
                try { await StopTakeover(); }
                finally { SetStatus("桌面接管已暂停，正在将图标交还 Explorer。", notify: true, exception: error); }
            }
        }, allowReadOnly: true);
    }

    private async Task RefreshTakeover(bool reload = false, bool refreshView = false, IReadOnlySet<string>? changedItems = null)
    {
        if (!_takeoverRequested) return;
        int generation = _takeoverGeneration;
        if (refreshView)
        {
            await _shell.Invoke(session =>
            {
                session.RefreshView();
                return true;
            });
            if (generation != _takeoverGeneration || _closing) return;
            if (_takeoverActive && _takeoverWatch?.Maintain() != true)
                throw new InvalidOperationException("桌面图标守护已中断。");
            _ignoreGenericRefreshUntil = Environment.TickCount64 + 600;
            Win32.KillTimer(Handle, DesktopChangeTimer);
            _desktopNeedsFullRead = false;
        }
        var read = await ReadRefreshedDesktop(allowRetry: refreshView || _takeoverActive, changedItems);
        if (generation != _takeoverGeneration || _closing) return;
        if (refreshView)
        {
            _ignoreGenericRefreshUntil = Environment.TickCount64 + 400;
            Win32.KillTimer(Handle, DesktopChangeTimer);
            _desktopNeedsFullRead = false;
        }
        if (!read.Complete)
        {
            if (!_takeoverActive) throw new InvalidOperationException("Explorer 尚未返回完整的桌面图标列表。");
            _nextTakeoverRead = Environment.TickCount64 + 1000;
            return;
        }

        var previous = _takeoverRead;
        bool changedView = previous is null || !SameView(read.View, previous.View);
        if (changedView || _takeoverWatch is { HasExited: true } ||
            (_looseIconsSuppressed && read.View.IconWindowVisible))
        {
            _takeoverActive = false;
            await ReleaseTakeoverWatch();
            if (generation != _takeoverGeneration || _closing) return;
        }
        if (_takeoverWatch is null)
        {
            var view = await _shell.Invoke(session => session.ReadIconViewState());
            if (view is not { } ready || !SameView(ready, read.View))
                throw new InvalidOperationException("Explorer 桌面视图已更换。");
            read = read with { View = ready };
            _looseIconsSuppressed = !ready.IconWindowVisible;
        }
        var next = LayoutStore.Copy(_layout);
        bool changedMetrics = read.Metrics is { } metrics && _nativeDesktopMetrics != metrics;
        if (read.Metrics is { } measured)
        {
            _nativeDesktopMetrics = measured;
            SetDesktopIconSize(next.LooseIconSizeDip ?? measured.IconSizeDip);
        }
        bool changed = ApplyTakeoverRenames(next, read);
        changed |= ImportLooseIcons(next, read);
        bool refreshScene = reload || !_takeoverActive || changed || changedView || changedMetrics || previous is null || !SameItems(previous, read);
        if (changed) QueueLayoutSave(next);
        var previousLayers = _desktopLayers.ToArray();
        _renames.Clear();
        _takeoverRead = read;
        if (changed) ApplyCommittedLayout(next, refreshDesktop: false);
        if (refreshScene)
        {
            bool rendered = await RefreshItems(reload, desktopFirstFrame: !_takeoverActive);
            if (generation != _takeoverGeneration || _closing) return;
            if (!rendered) throw new InvalidOperationException("无法准备自绘桌面的首帧。");
            foreach (var group in _groups) group.RefreshMembers();
            if (_looseIconsSuppressed && _desktopLayers.Count != 0) ClearDesktopLayers();
        }

        _desktopRoot = Win32.GetAncestor(read.View.ViewWindow, 2);
        bool layersChanged = !_desktopLayers.SequenceEqual(previousLayers);
        if (!_takeoverActive || changedView || layersChanged)
        {
            if (!PlaceGroupsAboveDesktop())
                throw new InvalidOperationException("无法在 Explorer 桌面上定位自绘图标层。");
        }
        if (refreshScene)
        {
            foreach (var group in _groups) Win32.UpdateWindow(group.Handle);
            if (!_takeoverActive || changedView || layersChanged)
            {
                var firstFrame = _desktopLayers.Count != 0 ? _desktopLayers[0].WhenRendered()
                    : _groups.Count != 0 ? _groups[0].WhenRendered() : Task.CompletedTask;
                await firstFrame.WaitAsync(TimeSpan.FromSeconds(3), _sessionEnding.Token);
                if (generation != _takeoverGeneration || _closing) return;
            }
        }
        if (_takeoverWatch is null)
        {
            try
            {
                _takeoverWatch = await DesktopTakeoverWatch.Start(read.View,
                    _sessionEnding.Token, watch => _startingTakeoverWatch = watch);
            }
            finally { _startingTakeoverWatch = null; }
        }
        if (generation != _takeoverGeneration || _closing) return;
        _takeoverActive = true;
        if (!_dragWarmedUp)
        {
            _dragWarmedUp = true;
            Win32.SetTimer(Handle, DragWarmUpTimer, 250, 0);
        }
        _nextTakeoverRead = Environment.TickCount64 + 30_000;
        if (!_startedAtSignIn) NotifyMissing(read);
    }

    private async Task<TakeoverRead> ReadRefreshedDesktop(bool allowRetry, IReadOnlySet<string>? changedItems = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await ReadTakeover(changedItems); }
            catch (DesktopShellException error) when (allowRetry && attempt < 5 &&
                error.Operation == "IFolderView::Items" && error.HResult == unchecked((int)0x80070490))
            {
                // Explorer populates the view asynchronously after IShellView::Refresh.
                await Task.Delay(80 * (attempt + 1));
            }
        }
    }

    private static bool SameItems(TakeoverRead left, TakeoverRead right) =>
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
            if (existing is not null && !DesktopTakeoverLayout.SameIdentity(existing, item.Identity)) continue;
            var destination = DesktopTakeoverLayout.Find(next, newName);
            if (destination is not null && destination != existing) continue;
            if (next.Groups.Any(group => group.Members.Contains(newName, StringComparer.OrdinalIgnoreCase) &&
                !StringComparer.OrdinalIgnoreCase.Equals(oldName, newName))) continue;
            if (existing is not null)
            {
                _desktopSelection.Rename(oldName, newName);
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

    private DesktopIconPlacement InitialPlacement(TakeoverDesktopItem item) =>
        DesktopTakeoverLayout.InitialPlacement(item.Name, item.Position ?? default, item.Identity, _monitors);

    private Task MoveTakeoverIcon(string name, GroupWindow? target, Win32.Point point)
    {
        string? before = target?.InsertBeforeAt(point);
        var next = LayoutStore.Copy(_layout);
        if (DesktopTakeoverLayout.MoveReference(next, target?.Group.Id, name, before))
        {
            if (target is null && _takeoverRead?.Items.TryGetValue(name, out var item) == true)
                StoreLooseDrop(next, new[] { name }, item.Name, point, default);
            Commit(next);
        }
        return Task.CompletedTask;
    }

    private Dictionary<string, string> Missing(TakeoverRead read)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _layout.Groups)
            foreach (string name in DesktopTakeoverLayout.ReferenceMembers(group))
                if (!MemberExists(name, read))
                    result[name] = group.Title;
        return result;
    }

    private HashSet<string> DismissedMissing => _dismissedMissing ??= File.Exists(DismissedMissingPath)
        ? File.ReadAllLines(DismissedMissingPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new(StringComparer.OrdinalIgnoreCase);

    private void NotifyMissing(TakeoverRead read)
    {
        var missing = Missing(read);
        if (DismissedMissing.RemoveWhere(name => !missing.ContainsKey(name)) > 0) SaveDismissedMissing();
        var (recheck, count) = _missingNotices.Observe(missing.Keys, DismissedMissing);
        if (recheck) _nextTakeoverRead = Environment.TickCount64 + 3000;
        // Refresh runs inside RunOperation. Waiting for a dialog here blocks every desktop gesture.
        if (count > 0)
            SetTray(1, $"未找到 {count} 个分组图标，已保留布局记录。可在托盘菜单中检查。", noticeFlags: 1);
    }

    private async Task ReviewMissing()
    {
        int generation = _takeoverGeneration;
        var read = await ReadTakeover();
        if (!_takeoverActive || _closing || generation != _takeoverGeneration || !read.Complete) return;
        var confirmed = Missing(read);
        if (confirmed.Count == 0)
        {
            SetStatus("当前布局没有未找到的图标。", notify: true);
            return;
        }
        string list = string.Join("\n", confirmed.Select(pair => $"{Path.GetFileName(pair.Key)} · {pair.Value}"));
        bool removeConfirmed = TaskDialogs.Confirm("DeskContainer · 未找到的图标",
            $"有 {confirmed.Count} 个布局项目在当前桌面未找到。",
            "保留的项目重新出现时，会回到原分组或位置。", list, "保留记录", "从布局移除");
        if (!_takeoverActive || _closing || generation != _takeoverGeneration) return;
        if (!removeConfirmed)
        {
            DismissedMissing.UnionWith(confirmed.Keys);
            SaveDismissedMissing();
            return;
        }

        var latest = await ReadTakeover();
        if (!_takeoverActive || generation != _takeoverGeneration || !latest.Complete || !SameView(read.View, latest.View)) return;
        var stillMissing = Missing(latest);
        var remove = confirmed.Keys.Where(stillMissing.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (remove.Count == 0) return;
        var next = LayoutStore.Copy(_layout);
        foreach (var group in next.Groups) group.Members.RemoveAll(remove.Contains);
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
            File.WriteAllLines(temporary, DismissedMissing);
            File.Move(temporary, DismissedMissingPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
