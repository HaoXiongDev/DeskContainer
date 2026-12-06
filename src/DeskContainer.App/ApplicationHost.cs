using System.ComponentModel;
using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost : IDisposable, IGroupWindowActions
{
    private const uint MouseClickMessage = 0x8005;
    private readonly NativeWindow _window;
    private NativeWindow? _menuWindow;
    private Process? _settingsProcess;
    private int? _transparencyPreview;
    private readonly WindowSynchronizationContext _context;
    private readonly ShellDispatcher _shell = new();
    private readonly GroupItemCatalog _catalog;
    private readonly Dictionary<uint, DesktopIconFont> _itemFonts = [];
    private double _desktopIconSize = 48;
    private bool _readingDesktopIcons;
    private readonly bool _bufferedPaintInitialized;
    private AppSettings _settings;
    private GroupAppearanceSettings _appearance;
    private bool _light;
    private DateTime _settingsWriteTime;
    private readonly LayoutStore _store;
    private readonly MoveJournalStore _journalStore;
    private readonly GroupShortcutMover _mover;
    private readonly OleApartment _ole = new();
    private DesktopChangeSubscription _changes;
    private MouseClickSubscription? _mouseClicks;
    private readonly List<(string OldName, string NewName)> _renames = [];
    private readonly List<GroupWindow> _groups = [];
    private DesktopLayout _layout = new();
    private IReadOnlyList<DesktopMonitor> _monitors = [];
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
    private nint _desktopRoot;
    private bool _resetShell, _refreshDisplays, _menuOpen, _closing;
    private bool _trayInstalled, _operationRunning;
    private string _status = "就绪";
    public nint Handle => _window.Handle;
    public bool Busy => _operationRunning || _groups.Any(group => group.IsManipulating) || _desktopLayers.Any(layer => layer.IsDragging);
    public bool ReadOnly => _store.ReadOnly;
    public bool CanEdit => !Busy && !ReadOnly && !_closing &&
        ((!_takeoverRequested && !UseTakeoverLayout) || TakeoverCanInteract);
    public bool CanMoveShortcuts => CanEdit && !_mover.JournalReadOnly;

    public ApplicationHost(LayoutStore? store = null, AppSettings? settings = null)
    {
        _settings = settings ?? new AppSettings();
        _appearance = _settings.ResolveAppearance();
        _light = _appearance.IsLight();
        _settingsWriteTime = File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName));
        _store = store ?? new LayoutStore();
        _journalStore = new MoveJournalStore(_store.DataDirectory);
        _mover = new GroupShortcutMover(_store, _journalStore);
        _catalog = new GroupItemCatalog(_shell);
        _window = new NativeWindow("DeskContainer", 0, 0x80, new(0, 0, 0, 0), 0, Procedure);
        _context = new WindowSynchronizationContext(Handle);
        SynchronizationContext.SetSynchronizationContext(_context);
        _changes = new DesktopChangeSubscription(Handle, 0x8004);
        _bufferedPaintInitialized = Win32.BufferedPaintInit() >= 0;
    }

    public void Run(string? settingsNotice = null)
    {
        _layout = _store.Load();
        var recovery = _mover.RecoverOnStartup(_layout);
        _layout = recovery.Layout;
        if (!ReadOnly) ApplyGroupPreferences(_settings);
        _monitors = DesktopCoordinates.GetMonitors();
        RebuildGroups();
        try { _mouseClicks = new MouseClickSubscription(Handle, MouseClickMessage); }
        catch (Win32Exception exception) { AppLog.Write("WARN", "无法注册分组外点击通知。", exception); }
        SetTray(0);
        if (settingsNotice is not null) SetStatus(settingsNotice, notify: true);
        Win32.SetTimer(Handle, 1, 1000, 0);
        RunOperation(async () =>
        {
            try { await ConnectShell(); }
            finally { await RefreshItems(); }
            if (recovery.SummaryMessage is not null)
                SetStatus(recovery.SummaryMessage, notify: recovery.NeedsAttention);
            else if (_store.Notice is not null || settingsNotice is null)
                SetStatus(_store.Notice ?? (_groups.Count == 0 ? "右键托盘图标创建分组。" : "分组已加载。"));
        }, allowReadOnly: true);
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
            PauseTakeover();
            _trayInstalled = false;
            SetTray(0);
            _resetShell = true;
            return 0;
        }
        switch (message)
        {
            case MouseClickMessage:
                foreach (var group in _groups)
                    if (group.Handle != lp) group.ClearSelection();
                foreach (var layer in _desktopLayers)
                    if (layer.Handle != lp) layer.ClearSelection();
                return 0;
            case 0x8002: _context.Dispatch(); return 0;
            case GroupAppearanceSettings.TransparencyPreviewMessage:
                if (_settingsProcess is not null && lp == _settingsProcess.Id &&
                    wp <= (nuint)GroupAppearanceSettings.MaximumBackgroundTransparency + 1)
                {
                    if (wp == 0 && !Busy) RefreshSettings();
                    SetTransparencyPreview(wp == 0 ? null : (int)wp - 1);
                }
                return 0;
            case 0x8003:
                if ((uint)lp is 0x205 or 0x202 or 0x203 or 0x7B) ShowMenu(null);
                return 0;
            case 0x8004:
                if (DesktopChangeSubscription.ReadRename(wp, lp) is { } rename &&
                    !IsInternalGroupStoragePath(rename.OldName) &&
                    !IsInternalGroupStoragePath(rename.NewName) &&
                    (DesktopTakeoverLayout.Find(_layout, rename.OldName) is not null ||
                     _layout.Groups.Any(group => group.Members.Contains(rename.OldName, StringComparer.OrdinalIgnoreCase)) ||
                     _renames.Any(pending => string.Equals(pending.NewName, rename.OldName, StringComparison.OrdinalIgnoreCase))))
                    _renames.Add(rename);
                return 0;
            case 0x0113:
                if (!_trayInstalled) SetTray(0);
                TickTakeover();
                if (!Busy && !_menuOpen) RefreshSettings();
                if (_renames.Count > 0 && !Busy && !ReadOnly && !_takeoverRequested) ApplyRenames();
                if (_refreshDisplays && !Busy) { _refreshDisplays = false; RefreshDisplays(); }
                if (_resetShell && !Busy)
                {
                    _resetShell = false;
                    PauseTakeover();
                    RunOperation(async () => { await _shell.Reset(); await ConnectShell(); await RefreshItems(reload: true); },
                        notifyErrors: false, allowReadOnly: true);
                }
                if (!_menuOpen && !Busy)
                {
                    PlaceGroupsAboveDesktop();
                    if ((_groups.Count != 0 || UseTakeoverLayout) && _desktopRoot != 0 && (!_takeoverRequested || _takeoverActive))
                        RefreshDesktopIconSize();
                }
                return 0;
            case 0x007E:
            case 0x001A: _refreshDisplays = true; return 0;
            case 0x0010:
                RunOperation(async () =>
                {
                    if (_takeoverRequested || _takeoverRead is not null || _takeoverWatch is not null) await StopTakeover();
                    _closing = true;
                    Win32.PostQuitMessage(0);
                }, allowReadOnly: true);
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
        bool recoverPending = _takeoverWatch is null;
        var (root, size) = await _shell.Invoke(session =>
        {
            if (recoverPending && session.ReadIconViewState() is { } view &&
                !DesktopTakeoverWatch.RecoverPending(view.ViewWindow, view.SessionId))
                throw new InvalidOperationException("桌面图标恢复记录等待重新核对。");
            return (Win32.GetAncestor(session.ViewWindowHandle, 2), session.ReadIconSizeDip());
        });
        _desktopRoot = root;
        if (size is double iconSize) SetDesktopIconSize(iconSize);
        var changes = new DesktopChangeSubscription(Handle, 0x8004);
        _changes.Dispose();
        _changes = changes;
        PlaceGroupsAboveDesktop();
    }

    private async void RefreshDesktopIconSize()
    {
        if (_readingDesktopIcons || _closing) return;
        _readingDesktopIcons = true;
        try
        {
            // Explorer can change the size with Ctrl+wheel without sending this window WM_SETTINGCHANGE.
            var size = await _shell.Invoke(session => session.ReadIconSizeDip());
            if (size is not double iconSize || iconSize == _desktopIconSize || Busy || _menuOpen || _closing) return;
            RunOperation(async () =>
            {
                SetDesktopIconSize(iconSize);
                await RefreshItems(reload: true);
                RenderDesktopLayers(refresh: true);
            }, notifyErrors: false, allowReadOnly: true);
        }
        catch (Exception exception)
        {
            if (!_closing)
            {
                _resetShell = true;
                AppLog.Write("WARN", "无法读取桌面图标大小。", exception);
            }
        }
        finally { _readingDesktopIcons = false; }
    }

    private void SetDesktopIconSize(double iconSize)
    {
        if (_desktopIconSize == iconSize) return;
        _desktopIconSize = iconSize;
        foreach (var group in _groups)
        {
            group.RefreshItemGrid();
            EnsureGroupFitsItems(group);
        }
    }

    private void EnsureGroupFitsItems(GroupWindow group)
    {
        var minimum = group.MinimumSize;
        var bounds = group.Bounds;
        if (bounds.Width < minimum.X || bounds.Height < minimum.Y) group.SetBounds(BoundsFor(group.Group));
    }

    public GroupItemGrid.Metrics GetItemGridMetrics(uint dpi)
    {
        if (!_itemFonts.TryGetValue(dpi, out var font))
        {
            font = new DesktopIconFont(dpi);
            _itemFonts.Add(dpi, font);
        }
        return GroupItemGrid.Metrics.Create(_desktopIconSize, dpi, font);
    }

    private void PlaceGroupsAboveDesktop()
    {
        nint below = _desktopRoot;
        foreach (var layer in _desktopLayers)
            if (layer.PlaceAbove(below)) below = layer.Handle;
        for (int index = _groups.Count - 1; index >= 0; index--)
        {
            var group = _groups[index];
            if (group.PlaceAboveDesktop(below)) below = group.Handle;
        }
    }

    private void RefreshDisplays()
    {
        try
        {
            _monitors = DesktopCoordinates.GetMonitors();
            RebuildGroups();
        }
        catch (Exception exception) { SetStatus(exception.Message, exception: exception); }
    }

    private void ApplyGroupPreferences(AppSettings settings)
    {
        var next = LayoutStore.Copy(_layout);
        bool changed = false;
        foreach (var group in next.Groups)
        {
            if (!settings.Groups.TryGetValue(group.Id, out var preferences) ||
                (group.Title == preferences.Title && group.MoveShortcutsOnDrop == preferences.MoveShortcutsOnDrop)) continue;
            group.Title = preferences.Title;
            group.MoveShortcutsOnDrop = preferences.MoveShortcutsOnDrop;
            changed = true;
        }
        if (changed)
        {
            _store.Save(next);
            _layout = next;
            foreach (var window in _groups)
                window.UpdateGroup(next.Groups.Single(group => group.Id == window.Group.Id));
        }
    }

    private void RefreshSettings()
    {
        if (_settingsProcess is { HasExited: true })
        {
            _settingsProcess.Dispose();
            _settingsProcess = null;
            SetTransparencyPreview(null);
        }
        DateTime writeTime = File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName));
        if (writeTime != _settingsWriteTime)
        {
            var settings = AppSettingsStore.LoadOrCreate(AppContext.BaseDirectory, out string? notice);
            if (notice is not null)
            {
                _settingsWriteTime = writeTime;
                SetStatus(notice, notify: true);
                return;
            }
            try { if (!ReadOnly) ApplyGroupPreferences(settings); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _settingsWriteTime = writeTime;
                SetStatus(error.Message, notify: true, exception: error);
                return;
            }
            _settings = settings;
            _appearance = settings.ResolveAppearance();
            _settingsWriteTime = writeTime;
            _light = _appearance.IsLight();
            foreach (var group in _groups) group.SetAppearance(_appearance, _light);
            return;
        }
        bool light = _appearance.IsLight();
        if (light == _light) return;
        _light = light;
        foreach (var group in _groups) group.SetAppearance(_appearance, light);
    }

    private void SetTransparencyPreview(int? transparency)
    {
        if (_transparencyPreview == transparency) return;
        _transparencyPreview = transparency;
        foreach (var group in _groups) group.SetTransparencyPreview(transparency);
    }

    private void ApplyRenames() => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        foreach (var rename in _renames)
        {
            if (DesktopTakeoverLayout.Find(next, rename.OldName) is { } placement &&
                DesktopTakeoverLayout.Find(next, rename.NewName) is null)
            {
                next.DesktopIcons.Remove(placement);
                DesktopTakeoverLayout.Put(next, placement with { ParsingName = rename.NewName });
            }
            foreach (var group in next.Groups)
                for (int index = 0; index < group.Members.Count; index++)
                    if (string.Equals(group.Members[index], rename.OldName, StringComparison.OrdinalIgnoreCase))
                        group.Members[index] = rename.NewName;
        }
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in next.Groups) group.Members.RemoveAll(member => !identities.Add(member));
        Commit(next);
        _renames.Clear();
        await RefreshItems();
        AppLog.Write("INFO", "分组成员重命名已同步。");
    }, notifyErrors: false);

    private DesktopMonitor MonitorFor(DesktopGroup group) =>
        _monitors.FirstOrDefault(monitor => monitor.Id == group.MonitorId) ?? _monitors.FirstOrDefault(monitor => monitor.Primary) ?? _monitors[0];

    public GroupSnap CreateGroupSnap(GroupWindow source) =>
        new(_groups.Where(group => group != source).Select(group => group.Bounds).ToArray(), _monitors, _settings.GroupSnap);

    public void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical)
    {
        long now = Environment.TickCount64;
        int neighbor = 0;
        EdgeGlow? sourceHorizontal = null, sourceVertical = null;
        foreach (var group in _groups)
        {
            if (group == source) continue;
            EdgeGlow? horizontalEdge = null, verticalEdge = null;
            if (horizontal is { } x && x.NeighborIndex == neighbor)
            {
                sourceHorizontal = x.Edge with { Partner = group.Group.Id };
                horizontalEdge = x.Edge.Opposite with { Partner = source.Group.Id };
            }
            if (vertical is { } y && y.NeighborIndex == neighbor)
            {
                sourceVertical = y.Edge with { Partner = group.Group.Id };
                verticalEdge = y.Edge.Opposite with { Partner = source.Group.Id };
            }
            group.SetSnapGlow(horizontalEdge, verticalEdge, now);
            neighbor++;
        }
        source.SetSnapGlow(sourceHorizontal, sourceVertical, now);
    }

    private Win32.Rect BoundsFor(DesktopGroup group)
    {
        var monitor = MonitorFor(group);
        double scale = monitor.Dpi / 96d;
        var minimum = GetItemGridMetrics(monitor.Dpi).MinimumSize(group.Members.Count, value => (int)Math.Round(value * scale));
        int width = Math.Min(monitor.WorkArea.Width, Math.Max(minimum.X, (int)Math.Round(group.Width * scale)));
        int height = Math.Min(monitor.WorkArea.Height, Math.Max(minimum.Y, (int)Math.Round(group.Height * scale)));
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
        group.Width = Math.Max(140, bounds.Width / scale);
        group.Height = Math.Max(100, bounds.Height / scale);
    }

    private void RebuildGroups()
    {
        ClearDesktopLayers();
        foreach (var group in _groups) group.Dispose();
        _groups.Clear();
        ClearItemFonts();
        ApplyCommittedLayout(_layout);
    }

    private void ClearItemFonts()
    {
        foreach (var font in _itemFonts.Values) font.Dispose();
        _itemFonts.Clear();
    }

    private async void RunOperation(Func<Task> operation, bool notifyErrors = true, bool allowReadOnly = false)
    {
        if (Busy || _closing) return;
        _operationRunning = true;
        try
        {
            if (ReadOnly && !allowReadOnly) throw new InvalidOperationException(_store.Notice);
            await operation();
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, notifyErrors, exception);
            _resetShell |= exception is DesktopShellException;
        }
        finally
        {
            _operationRunning = false;
            foreach (var group in _groups) group.Invalidate();
        }
    }

    public void ShowGroupMenu(GroupWindow target) => ShowMenu(target);

    public void ShowItemMenu(GroupWindow target, string item, Win32.Point cursor) => ShowMenu(target, item, cursor);

    public async void ShowMenu(GroupWindow? target, string? item = null, Win32.Point? location = null)
    {
        if (_menuOpen || _closing) return;
        _menuOpen = true;
        nint menu = 0;
        try
        {
            // Capture Explorer selection before activating the popup owner.
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] selected = [];
            if (target is not null && item is null && !Busy && !ReadOnly)
            {
                if (UseTakeoverLayout) selected = _desktopLayers.Select(layer => layer.SelectedItem).OfType<string>().ToArray();
                else
                {
                    try { selected = await _shell.Invoke(session => session.ReadSnapshot(DesktopItemScope.Selected).Items.Select(item => item.ParsingName).ToArray()); }
                    catch (Exception exception) { SetStatus(exception.Message, notify: true, exception: exception); _resetShell = true; }
                }
            }
            int blockedSystemCount = 0;
            string[] eligibleSelected = UseTakeoverLayout ? selected : GroupStoragePaths.FilterOutSystemDesktopIcons(selected, userProfile, out blockedSystemCount);
            bool onlySystemSelected = selected.Length > 0 && eligibleSelected.Length == 0;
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
            bool editable = CanEdit;
            bool canMove = editable && !_mover.JournalReadOnly;
            if (item is not null)
            {
                Item("打开", () => OpenItem(item), !Busy);
                Item("属性", () => OpenItem(item, properties: true), !Busy);
                Win32.AppendMenu(menu, 0x800, 0, null);
                if (target is null)
                {
                    foreach (var other in _groups)
                        Item($"加入“{other.Group.Title}”", () => RunOperation(() => AddMembers(other.Group.Id, [item])), editable);
                }
                else if (target.Group.IsMovedItem(item))
                {
                    Item("移回桌面", () => RestoreGroupItems(target, [item]), canMove);
                    foreach (var other in _groups.Where(group => group != target))
                        Item($"移到“{other.Group.Title}”", () => TransferMovedItem(target, other, item), canMove);
                }
                else
                {
                    Item("从分组移出", () => RemoveSelected(target, [item]), editable);
                    if (UseTakeoverLayout || !GroupStoragePaths.IsSystemDesktopIcon(item, userProfile))
                    {
                        foreach (var other in _groups.Where(group => group != target))
                            Item($"移到“{other.Group.Title}”", () => RunOperation(() => AddMembers(other.Group.Id, [item])), editable);
                    }
                }
            }
            else if (target is null)
            {
                Win32.AppendMenu(menu, 1, 0, Busy ? "正在处理桌面操作…" : _status);
                Win32.AppendMenu(menu, 0x800, 0, null);
                if (_mover.AttentionEntries.Count > 0)
                {
                    Item($"查看待处理恢复项（{_mover.AttentionEntries.Count}）", ShowAttentionItems, !Busy);
                    Item("重新核对恢复记录", RetryRecovery, !Busy);
                    Win32.AppendMenu(menu, 0x800, 0, null);
                }
                Item("创建分组", CreateGroup, editable);
                bool takeoverStarted = _takeoverRequested || UseTakeoverLayout;
                Item(takeoverStarted ? "交还原生桌面图标" : "接管桌面图标", ToggleTakeover, !Busy && (takeoverStarted || !ReadOnly));
                if (_takeoverActive && _takeoverRead is not null)
                    Item("检查未找到的布局图标…", () => RunOperation(async () => await ReviewMissing(await ReadTakeover(), force: true)), editable);
                Item("打开存储总目录", OpenStorageRoot, !Busy);
                Item("设置…", OpenSettings);
                Item("恢复布局", () => RunOperation(RestoreLayout, allowReadOnly: true), !Busy && _groups.Count > 0);
            }
            else
            {
                if (onlySystemSelected)
                {
                    Win32.AppendMenu(menu, 1, 0, "系统图标不支持移入分组");
                }
                else
                {
                    bool moveToStorage = !UseTakeoverLayout && target.Group.MoveShortcutsOnDrop;
                    string verb = moveToStorage ? "移入" : "加入";
                    string suffix = blockedSystemCount > 0 ? $"（已忽略 {blockedSystemCount} 个系统图标）" : "";
                    bool canAddToGroup = (moveToStorage ? canMove : editable) && eligibleSelected.Length > 0;
                    Item($"{verb}选中的 {eligibleSelected.Length} 项{suffix}",
                        () => AddSelected(target, eligibleSelected), canAddToGroup);
                }
                var selectedMembers = target.Group.Members.Where(name =>
                    selected.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    string.Equals(name, target.SelectedItem, StringComparison.OrdinalIgnoreCase)).ToArray();
                bool onlyMovedSelected = selectedMembers.Length > 0 && selectedMembers.All(target.Group.IsMovedItem);
                bool hasMovedSelected = selectedMembers.Any(target.Group.IsMovedItem);
                Item(onlyMovedSelected ? "将选中项移回桌面" : "从分组移出选中项",
                    () => RemoveOrRestoreSelected(target, selectedMembers),
                    (hasMovedSelected ? canMove : editable) && selectedMembers.Length > 0);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("打开分组文件夹", () => OpenGroupFolder(target), !Busy);
                Item("撤销最近一次移入", () => UndoLastMoveIn(target.Group.Id), canMove && _mover.HasUndoableMoveIn(_layout, target.Group.Id));
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("紧凑包裹图标", () => RunOperation(() => CompactGroup(target)), editable && target.Group.Members.Count > 0);
                Item("按名称排序", () => RunOperation(() => SortGroup(target)), editable && target.Group.Members.Count > 1);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("设置…", OpenSettings);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("移除分组", () => RemoveGroup(target),
                    (target.Group.MovedItems.Count > 0 || !string.IsNullOrWhiteSpace(target.Group.FolderPath)) ? canMove : editable);
            }
            if (item is null)
            {
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("退出", () => Win32.PostMessage(Handle, 0x10, 0, 0), !Busy);
            }
            Win32.GetCursorPos(out var cursor);
            cursor = location ?? cursor;
            // Activating the host would also raise the desktop groups it owns.
            _menuWindow ??= new NativeWindow("DeskContainer.Menu", 0, 0x80, new(0, 0, 0, 0), 0, static (_, _, _) => null);
            nint menuOwner = _menuWindow.Handle;
            Win32.SetForegroundWindow(menuOwner);
            uint chosen = Win32.TrackPopupMenu(menu, 0x102, cursor.X, cursor.Y, 0, menuOwner, 0);
            Win32.PostMessage(menuOwner, 0, 0, 0);
            if (actions.TryGetValue(chosen, out var action)) action();
        }
        catch (Exception exception) { SetStatus(exception.Message, notify: true, exception: exception); }
        finally { if (menu != 0) Win32.DestroyMenu(menu); _menuOpen = false; }
    }

    private void OpenSettings()
    {
        if (_settingsProcess is { HasExited: false })
        {
            nint settingsWindow = _settingsProcess.MainWindowHandle;
            if (settingsWindow != 0)
            {
                Win32.ShowWindow(settingsWindow, 9);
                Win32.SetForegroundWindow(settingsWindow);
            }
            return;
        }
        _settingsProcess?.Dispose();
        _settingsProcess = null;
        SetTransparencyPreview(null);
        string executable = Path.Combine(AppContext.BaseDirectory, "Settings", "DeskContainer.Settings.exe");
        if (!File.Exists(executable))
        {
            SetStatus("找不到设置程序。请使用包含 Settings 文件夹的完整发布版。", notify: true);
            return;
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName));
        startInfo.ArgumentList.Add(Path.Combine(_store.DataDirectory, "layout.json"));
        startInfo.ArgumentList.Add(Handle.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _settingsProcess = Process.Start(startInfo);
    }

    private void CreateGroup() => RunOperation(() =>
    {
        if (_layout.Groups.Count >= 100) throw new InvalidOperationException("分组数量已达到上限。");
        Win32.GetCursorPos(out var cursor);
        var monitor = _monitors.FirstOrDefault(item => cursor.X >= item.WorkArea.Left && cursor.X < item.WorkArea.Right && cursor.Y >= item.WorkArea.Top && cursor.Y < item.WorkArea.Bottom) ?? _monitors[0];
        var next = LayoutStore.Copy(_layout);
        var defaults = _settings.NewGroup;
        var group = new DesktopGroup
        {
            Title = $"分组 {next.Groups.Count + 1}",
            MonitorId = monitor.Id,
            X = 40 + next.Groups.Count % 5 * 28,
            Y = 40 + next.Groups.Count % 5 * 28,
            Width = defaults.WidthDip,
            Height = defaults.HeightDip,
            MoveShortcutsOnDrop = !UseTakeoverLayout && defaults.MoveShortcutsOnDrop,
        };
        if (!UseTakeoverLayout) _mover.EnsureGroupFolder(group, next);
        next.Groups.Add(group);
        Commit(next);
        SetStatus(group.MoveShortcutsOnDrop
            ? "分组已创建。拖入桌面文件或文件夹即可移入分组。"
            : "分组已创建。拖入桌面文件或文件夹即可加入分组。");
        return Task.CompletedTask;
    });

    private void AddSelected(GroupWindow target, string[] selected)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        int blockedSystemCount = 0;
        string[] allowed = UseTakeoverLayout ? selected : GroupStoragePaths.FilterOutSystemDesktopIcons(selected, userProfile, out blockedSystemCount);
        if (allowed.Length == 0)
        {
            SetStatus("系统图标不支持移入分组，已留在原位。", notify: true);
            return;
        }

        if (!UseTakeoverLayout && target.Group.MoveShortcutsOnDrop)
        {
            AddDroppedFiles(target.Group.Id, selected);
            return;
        }

        RunOperation(async () =>
        {
            await AddMembers(target.Group.Id, allowed);
            if (blockedSystemCount > 0)
                SetStatus($"已加入 {allowed.Length} 项（已拦截 {blockedSystemCount} 个系统图标）。", notify: true);
        });
    }

    private async Task AddMembers(Guid targetId, string[] selected)
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] allowed = UseTakeoverLayout && _takeoverRead is { } read ? selected.Where(read.Items.ContainsKey).ToArray() :
            GroupStoragePaths.FilterOutSystemDesktopIcons(selected, userProfile, out _);
        if (allowed.Length == 0) throw new InvalidOperationException("系统图标不支持加入分组。");

        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == targetId);
        foreach (string member in allowed)
        {
            foreach (var other in next.Groups.Where(other => other.Id != group.Id)) other.Members.RemoveAll(existing => string.Equals(existing, member, StringComparison.OrdinalIgnoreCase));
            if (!group.Members.Contains(member, StringComparer.OrdinalIgnoreCase)) group.Members.Add(member);
            if (_takeoverRead?.Items.TryGetValue(member, out var item) == true &&
                (DesktopTakeoverLayout.Find(next, member) is not { } placement || !DesktopTakeoverLayout.SameIdentity(placement, item)))
                DesktopTakeoverLayout.Put(next, InitialPlacement(next, item));
        }
        Commit(next);
        await RefreshItems();
        SetStatus("已加入分组。");
    }

    private void RemoveSelected(GroupWindow target, string[] selected) => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        next.Groups.Single(group => group.Id == target.Group.Id).Members.RemoveAll(member => selected.Contains(member, StringComparer.OrdinalIgnoreCase));
        Commit(next);
        await RefreshItems();
        SetStatus("已解除选中项的分组关系。");
    });

    private void Commit(DesktopLayout next)
    {
        _store.Save(next);
        ApplyCommittedLayout(next);
    }

    private void ApplyCommittedLayout(DesktopLayout next)
    {
        _layout = next;
        var pendingGroups = next.Groups.ToDictionary(group => group.Id);
        for (int index = _groups.Count - 1; index >= 0; index--)
        {
            var window = _groups[index];
            if (!pendingGroups.Remove(window.Group.Id, out var group))
            {
                _groups.RemoveAt(index);
                window.Dispose();
                continue;
            }

            bool wasEmpty = window.Group.Members.Count == 0;
            window.UpdateGroup(group);
            if (wasEmpty && group.Members.Count > 0) EnsureGroupFitsItems(window);
        }

        int existingCount = _groups.Count;
        foreach (var group in next.Groups)
        {
            if (!pendingGroups.ContainsKey(group.Id)) continue;
            var window = new GroupWindow(this, Handle, group, BoundsFor(group), _appearance, _light);
            window.SetTransparencyPreview(_transparencyPreview);
            _groups.Add(window);
        }
        if (UseTakeoverLayout && !RenderDesktopLayers()) throw new InvalidOperationException("无法呈现自绘桌面图标。");
        if (_groups.Count != existingCount || UseTakeoverLayout) PlaceGroupsAboveDesktop();
    }

    private bool IsInternalGroupStoragePath(string path) =>
        GroupStoragePaths.IsUnderDirectory(path, _mover.StorageRoot) ||
        GroupStoragePaths.IsUnderDirectory(path, GroupStoragePaths.GetGroupsRoot(_store.DataDirectory));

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
            Flags = 1 | 2 | 4, Callback = 0x8003, Icon = NativeWindow.ApplicationIcon,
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
        _settingsProcess?.Dispose();
        _mouseClicks?.Dispose();
        Win32.KillTimer(Handle, 1);
        _takeoverWatch?.Dispose();
        ClearDesktopLayers();
        _changes.Dispose();
        SetTray(2);
        foreach (var group in _groups) group.Dispose();
        ClearItemFonts();
        _catalog.Dispose();
        _shell.Dispose();
        SynchronizationContext.SetSynchronizationContext(null);
        _menuWindow?.Dispose();
        _window.Dispose();
        if (_bufferedPaintInitialized) Win32.BufferedPaintUnInit();
        _ole.Dispose();
    }
}
