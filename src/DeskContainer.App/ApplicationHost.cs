using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class ApplicationHost : IDisposable
{
    private readonly NativeWindow _window;
    private readonly WindowSynchronizationContext _context;
    private readonly ShellDispatcher _shell = new();
    private readonly LayoutStore _store;
    private DesktopChangeSubscription _changes;
    private readonly List<(string OldName, string NewName)> _renames = [];
    private readonly List<GroupWindow> _groups = [];
    private DesktopLayout _layout = new();
    private IReadOnlyList<DesktopMonitor> _monitors = [];
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
    private nint _desktopRoot;
    private bool _resetShell, _refreshDisplays, _menuOpen, _closing;
    private bool _trayInstalled;
    private string _status = "就绪";
    public nint Handle => _window.Handle;
    public bool Busy { get; private set; }
    public bool ReadOnly => _store.ReadOnly;

    public ApplicationHost(LayoutStore? store = null)
    {
        _store = store ?? new LayoutStore();
        _window = new NativeWindow("DeskContainer", 0, 0x80, new(0, 0, 0, 0), 0, Procedure);
        _context = new WindowSynchronizationContext(Handle);
        SynchronizationContext.SetSynchronizationContext(_context);
        _changes = new DesktopChangeSubscription(Handle, 0x8004);
    }

    public void Run()
    {
        _layout = _store.Load();
        _monitors = DesktopCoordinates.GetMonitors();
        RebuildGroups();
        SetTray(0);
        Win32.SetTimer(Handle, 1, 1000, 0);
        RunOperation(async () =>
        {
            await ConnectShell();
            SetStatus(_store.Notice ?? (_groups.Count == 0 ? "右键托盘图标创建分组。" : "分组已加载。通过托盘“恢复布局”应用图标位置。"));
        });
        int result;
        while ((result = Win32.GetMessage(out var message, 0, 0, 0)) > 0)
        {
            Win32.TranslateMessage(in message);
            Win32.DispatchMessage(in message);
        }
        if (result < 0) throw new InvalidOperationException("窗口消息循环失败。");
    }

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        if (message == _taskbarCreated)
        {
            _trayInstalled = false;
            SetTray(0);
            _resetShell = true;
            return 0;
        }
        switch (message)
        {
            case 0x8002: _context.Dispatch(); return 0;
            case 0x8003:
                if ((uint)lp is 0x205 or 0x202 or 0x203 or 0x7B) ShowMenu(null);
                return 0;
            case 0x8004:
                if (DesktopChangeSubscription.ReadRename(wp, lp) is { } rename &&
                    (_layout.Groups.Any(group => group.Members.Contains(rename.OldName, StringComparer.OrdinalIgnoreCase)) ||
                     _renames.Any(pending => string.Equals(pending.NewName, rename.OldName, StringComparison.OrdinalIgnoreCase))))
                    _renames.Add(rename);
                return 0;
            case 0x0113:
                if (!_trayInstalled) SetTray(0);
                if (_renames.Count > 0 && !Busy && !ReadOnly) ApplyRenames();
                if (_refreshDisplays && !Busy) { _refreshDisplays = false; RefreshDisplays(); }
                if (_resetShell && !Busy)
                {
                    _resetShell = false;
                    RunOperation(async () => { await _shell.Reset(); await ConnectShell(); }, notifyErrors: false);
                }
                if (!_menuOpen) foreach (var group in _groups) group.PlaceAboveDesktop(_desktopRoot);
                return 0;
            case 0x007E:
            case 0x001A: _refreshDisplays = true; return 0;
            case 0x0010:
                if (!Busy) { _closing = true; Win32.PostQuitMessage(0); }
                return 0;
            case 0x0011: return Busy ? 0 : 1; // WM_QUERYENDSESSION
            case 0x0016:
                if (wp != 0) { _closing = true; Win32.PostQuitMessage(0); }
                return 0;
        }
        return null;
    }

    private async Task ConnectShell()
    {
        _desktopRoot = await _shell.Invoke(session =>
        {
            session.ReadSnapshot();
            return Win32.GetAncestor(session.ViewWindowHandle, 2);
        });
        var changes = new DesktopChangeSubscription(Handle, 0x8004);
        _changes.Dispose();
        _changes = changes;
        foreach (var group in _groups) group.PlaceAboveDesktop(_desktopRoot);
    }

    private void RefreshDisplays()
    {
        try { _monitors = DesktopCoordinates.GetMonitors(); RebuildGroups(); }
        catch (Exception exception) { SetStatus(exception.Message, exception: exception); }
    }

    private void ApplyRenames() => RunOperation(() =>
    {
        var next = LayoutStore.Copy(_layout);
        foreach (var rename in _renames)
        {
            foreach (var group in next.Groups)
                for (int index = 0; index < group.Members.Count; index++)
                    if (string.Equals(group.Members[index], rename.OldName, StringComparison.OrdinalIgnoreCase))
                        group.Members[index] = rename.NewName;
        }
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in next.Groups) group.Members.RemoveAll(member => !identities.Add(member));
        Commit(next);
        _renames.Clear();
        AppLog.Write("INFO", "分组成员重命名已同步。");
        return Task.CompletedTask;
    }, notifyErrors: false);

    private DesktopMonitor MonitorFor(DesktopGroup group) =>
        _monitors.FirstOrDefault(monitor => monitor.Id == group.MonitorId) ?? _monitors.FirstOrDefault(monitor => monitor.Primary) ?? _monitors[0];

    private Win32.Rect BoundsFor(DesktopGroup group)
    {
        var monitor = MonitorFor(group);
        double scale = monitor.Dpi / 96d;
        int width = Math.Min(monitor.WorkArea.Width, (int)Math.Round(group.Width * scale));
        int height = Math.Min(monitor.WorkArea.Height, (int)Math.Round(group.Height * scale));
        int x = monitor.WorkArea.Left + (int)Math.Round(group.X * scale);
        int y = monitor.WorkArea.Top + (int)Math.Round(group.Y * scale);
        return new(Math.Clamp(x, monitor.WorkArea.Left, monitor.WorkArea.Right - width),
            Math.Clamp(y, monitor.WorkArea.Top, monitor.WorkArea.Bottom - height), width, height);
    }

    private void StoreBounds(DesktopGroup group, Win32.Rect bounds)
    {
        var center = new Win32.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var monitor = _monitors.FirstOrDefault(item => center.X >= item.WorkArea.Left && center.X < item.WorkArea.Right && center.Y >= item.WorkArea.Top && center.Y < item.WorkArea.Bottom)
            ?? _monitors.First(item => item.Primary);
        double scale = monitor.Dpi / 96d;
        group.MonitorId = monitor.Id;
        group.X = (bounds.Left - monitor.WorkArea.Left) / scale;
        group.Y = (bounds.Top - monitor.WorkArea.Top) / scale;
        group.Width = bounds.Width / scale;
        group.Height = bounds.Height / scale;
    }

    private void RebuildGroups()
    {
        foreach (var group in _groups) group.Dispose();
        _groups.Clear();
        foreach (var group in _layout.Groups)
        {
            var window = new GroupWindow(this, group, BoundsFor(group));
            _groups.Add(window);
            window.PlaceAboveDesktop(_desktopRoot);
        }
    }

    private async void RunOperation(Func<Task> operation, bool notifyErrors = true)
    {
        if (Busy || _closing) return;
        Busy = true;
        foreach (var group in _groups) group.Invalidate();
        try
        {
            if (ReadOnly) throw new InvalidOperationException(_store.Notice);
            await operation();
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, notifyErrors, exception);
            _resetShell = exception is DesktopShellException;
            RebuildGroups();
        }
        finally
        {
            Busy = false;
            foreach (var group in _groups) group.Invalidate();
        }
    }

    public async void ShowMenu(GroupWindow? target)
    {
        if (_menuOpen || _closing) return;
        _menuOpen = true;
        nint menu = 0;
        try
        {
            // Capture Explorer selection before activating the popup owner.
            string[] selected = [];
            if (!Busy && !ReadOnly)
            {
                try { selected = await _shell.Invoke(session => session.ReadSnapshot(DesktopItemScope.Selected).Items.Select(item => item.ParsingName).ToArray()); }
                catch (Exception exception) { SetStatus(exception.Message, notify: true, exception: exception); _resetShell = true; }
            }
            menu = Win32.CreatePopupMenu();
            if (menu == 0) throw new InvalidOperationException("无法创建托盘菜单。");
            var actions = new Dictionary<uint, Action>();
            uint command = 1;
            void Item(string label, Action action, bool enabled = true)
            {
                uint id = command++;
                Win32.AppendMenu(menu, enabled ? 0u : 1u, id, label);
                actions.Add(id, action);
            }
            bool editable = !Busy && !ReadOnly;
            Win32.AppendMenu(menu, 1, 0, Busy ? "正在处理桌面操作…" : _status);
            Win32.AppendMenu(menu, 0x800, 0, null);
            if (target is null)
            {
                Item("创建分组", CreateGroup, editable);
                foreach (var group in _groups.ToArray())
                    Item($"将选中的 {selected.Length} 项加入“{group.Group.Title}”", () => AddSelected(group, selected), editable && selected.Length > 0);
                Item("恢复布局", () => RunOperation(() => Apply(LayoutStore.Copy(_layout), _layout.Groups.Select(group => group.Id).ToArray(), true)), editable && _groups.Count > 0);
            }
            else
            {
                Item($"加入选中的 {selected.Length} 项", () => AddSelected(target, selected), editable && selected.Length > 0);
                Item("从分组移出选中项", () => RemoveSelected(target, selected), editable && selected.Length > 0);
                Item("重新排列此分组", () => RunOperation(() => Apply(LayoutStore.Copy(_layout), [target.Group.Id], true)), editable);
                Item("移除分组", () => RemoveGroup(target), editable);
            }
            Win32.AppendMenu(menu, 0x800, 0, null);
            Item("退出", () => Win32.PostMessage(Handle, 0x10, 0, 0), !Busy);
            Win32.GetCursorPos(out var cursor);
            Win32.SetForegroundWindow(Handle);
            uint chosen = Win32.TrackPopupMenu(menu, 0x102, cursor.X, cursor.Y, 0, Handle, 0);
            Win32.PostMessage(Handle, 0, 0, 0);
            if (actions.TryGetValue(chosen, out var action)) action();
        }
        catch (Exception exception) { SetStatus(exception.Message, notify: true, exception: exception); }
        finally { if (menu != 0) Win32.DestroyMenu(menu); _menuOpen = false; }
    }

    private void CreateGroup() => RunOperation(() =>
    {
        if (_layout.Groups.Count >= 100) throw new InvalidOperationException("分组数量已达到上限。");
        Win32.GetCursorPos(out var cursor);
        var monitor = _monitors.FirstOrDefault(item => cursor.X >= item.WorkArea.Left && cursor.X < item.WorkArea.Right && cursor.Y >= item.WorkArea.Top && cursor.Y < item.WorkArea.Bottom) ?? _monitors[0];
        var next = LayoutStore.Copy(_layout);
        next.Groups.Add(new DesktopGroup { Title = $"分组 {next.Groups.Count + 1}", MonitorId = monitor.Id, X = 40 + next.Groups.Count % 5 * 28, Y = 40 + next.Groups.Count % 5 * 28 });
        Commit(next);
        SetStatus("分组已创建。右键分组标题可加入选中的桌面图标。");
        return Task.CompletedTask;
    });

    private void AddSelected(GroupWindow target, string[] selected) => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == target.Group.Id);
        foreach (string member in selected)
        {
            foreach (var other in next.Groups.Where(other => other.Id != group.Id)) other.Members.RemoveAll(existing => string.Equals(existing, member, StringComparison.OrdinalIgnoreCase));
            if (!group.Members.Contains(member, StringComparer.OrdinalIgnoreCase)) group.Members.Add(member);
        }
        await Apply(next, [group.Id], false);
    });

    private void RemoveSelected(GroupWindow target, string[] selected) => RunOperation(() =>
    {
        var next = LayoutStore.Copy(_layout);
        next.Groups.Single(group => group.Id == target.Group.Id).Members.RemoveAll(member => selected.Contains(member, StringComparer.OrdinalIgnoreCase));
        Commit(next);
        SetStatus("已解除选中项的分组关系。");
        return Task.CompletedTask;
    });

    private void RemoveGroup(GroupWindow target) => RunOperation(() =>
    {
        var next = LayoutStore.Copy(_layout);
        next.Groups.RemoveAll(group => group.Id == target.Group.Id);
        Commit(next);
        SetStatus("分组已移除，桌面项已保留。");
        return Task.CompletedTask;
    });

    public void MoveGroup(GroupWindow target, Win32.Rect original)
    {
        if (Busy || ReadOnly) { target.SetBounds(original); return; }
        RunOperation(async () =>
        {
            var next = LayoutStore.Copy(_layout);
            StoreBounds(next.Groups.Single(group => group.Id == target.Group.Id), target.Bounds);
            await Apply(next, [target.Group.Id], false);
        });
    }

    private void Commit(DesktopLayout next)
    {
        _store.Save(next);
        _layout = next;
        RebuildGroups();
    }

    private async Task Apply(DesktopLayout next, Guid[] groupIds, bool allowMissing)
    {
        var content = _groups.Where(window => groupIds.Contains(window.Group.Id)).ToDictionary(window => window.Group.Id, window => window.Content);
        // Every request, including recovery requests, is resolved in the same Shell session.
        var result = await _shell.Invoke(session =>
        {
            var snapshot = session.ReadSnapshot();
            if (snapshot.AutoArrangeEnabled) throw new InvalidOperationException("请先在桌面“查看”菜单关闭“自动排列图标”。");
            var requests = new List<DesktopMoveRequest>();
            foreach (var group in next.Groups.Where(group => groupIds.Contains(group.Id) && group.Members.Count > 0))
            {
                var bounds = content[group.Id];
                var start = DesktopCoordinates.ScreenToView(session.ViewWindowHandle, new(bounds.Left, bounds.Top));
                var end = DesktopCoordinates.ScreenToView(session.ViewWindowHandle, new(bounds.Right, bounds.Bottom));
                var positions = GroupLayout.Arrange(group.Members.Count,
                    start.X + snapshot.View.SpacingX / 2, start.Y + snapshot.View.SpacingY / 2,
                    end.X - start.X, end.Y - start.Y, snapshot.View.SpacingX, snapshot.View.SpacingY);
                for (int index = 0; index < group.Members.Count; index++)
                    requests.Add(new(group.Members[index], positions[index].X, positions[index].Y));
            }
            if (requests.Count == 0) return (Move: (DesktopMoveResult?)null, Undo: Array.Empty<DesktopMoveRequest>());
            var identities = requests.Select(item => item.ParsingName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var undo = snapshot.Items.Where(item => identities.Contains(item.ParsingName) && item.HasPosition)
                .Select(item => new DesktopMoveRequest(item.ParsingName, item.X!.Value, item.Y!.Value)).ToArray();
            try
            {
                var move = session.MoveItems(requests);
                undo = move.Items.Where(item => item.OriginalX.HasValue && item.OriginalY.HasValue)
                    .Select(item => new DesktopMoveRequest(item.ParsingName, item.OriginalX!.Value, item.OriginalY!.Value)).ToArray();
                bool failed = move.BlockReason != DesktopMoveBlockReason.None || move.SubmitHResult < 0 || move.Items.Any(item =>
                    item.Status is DesktopMoveItemStatus.ReadBackFailed or DesktopMoveItemStatus.OriginalPositionUnavailable or DesktopMoveItemStatus.AutoArrangeBlocked ||
                    (!allowMissing && item.Status == DesktopMoveItemStatus.Missing));
                if (failed) throw new InvalidOperationException("部分图标移动失败，已尝试恢复原位置。");
                foreach (var group in next.Groups.Where(group => groupIds.Contains(group.Id)))
                {
                    var bounds = content[group.Id];
                    foreach (var item in move.Items.Where(item => group.Members.Contains(item.ParsingName, StringComparer.OrdinalIgnoreCase) && item.ActualX.HasValue))
                    {
                        var screen = DesktopCoordinates.ViewToScreen(session.ViewWindowHandle, new(item.ActualX!.Value, item.ActualY!.Value));
                        if (screen.X < bounds.Left || screen.X >= bounds.Right || screen.Y < bounds.Top || screen.Y >= bounds.Bottom)
                            throw new InvalidOperationException("网格对齐将图标移出了分组，请扩大分组或调整分组位置。");
                    }
                }
                return (Move: (DesktopMoveResult?)move, Undo: undo);
            }
            catch (Exception exception)
            {
                string recovery = RestorePositions(session, undo);
                throw new InvalidOperationException(exception.Message + recovery, exception);
            }
        });
        try { Commit(next); }
        catch (Exception exception)
        {
            string recovery = await _shell.Invoke(session => RestorePositions(session, result.Undo));
            throw new InvalidOperationException("布局保存失败。" + exception.Message + recovery, exception);
        }
        int missing = result.Move?.Items.Count(item => item.Status == DesktopMoveItemStatus.Missing) ?? 0;
        int adjusted = result.Move?.Items.Count(item => item.Status is DesktopMoveItemStatus.MovedToDifferentPosition or DesktopMoveItemStatus.NotMoved) ?? 0;
        SetStatus($"布局已保存。缺失 {missing} 项，网格调整或保持原位 {adjusted} 项。", notify: missing > 0);
    }

    private static string RestorePositions(DesktopShellSession session, DesktopMoveRequest[] undo)
    {
        if (undo.Length == 0) return "";
        try
        {
            var restored = session.MoveItems(undo);
            return restored.Items.All(item => item.ReachedRequestedPosition) ? "原位置已恢复。" : "部分原位置未能恢复，请检查桌面。";
        }
        catch (Exception exception) { return "恢复失败。" + exception.Message; }
    }

    private void SetStatus(string message, bool notify = false, Exception? exception = null)
    {
        _status = message;
        AppLog.Write(exception is not null ? "ERROR" : notify ? "WARN" : "INFO", message, exception);
        SetTray(1, notify ? message : null, exception is not null ? 3u : 2u);
    }

    private unsafe void SetTray(uint command, string? notice = null, uint noticeFlags = 2)
    {
        var data = new Win32.NotifyIcon
        {
            Size = (uint)sizeof(Win32.NotifyIcon), Window = Handle, Id = 1,
            Flags = 1 | 2 | 4, Callback = 0x8003, Icon = Win32.LoadIcon(0, 32512),
        };
        CopyText("DeskContainer · " + _status, data.Tip, 128);
        if (notice is not null)
        {
            data.Flags |= 0x10;
            CopyText(notice, data.Info, 256);
            CopyText("DeskContainer", data.InfoTitle, 64);
            data.InfoFlags = noticeFlags;
        }
        bool success = Win32.ShellNotifyIcon(command, ref data) != 0;
        if (command == 0) _trayInstalled = success;
        if (command == 1 && !success || command == 2) _trayInstalled = false;
    }

    private static unsafe void CopyText(string text, char* target, int capacity)
    {
        int length = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, length).CopyTo(new Span<char>(target, capacity));
        target[length] = '\0';
    }

    public void Dispose()
    {
        _closing = true;
        Win32.KillTimer(Handle, 1);
        _changes.Dispose();
        SetTray(2);
        foreach (var group in _groups) group.Dispose();
        _shell.Dispose();
        SynchronizationContext.SetSynchronizationContext(null);
        _window.Dispose();
    }
}
