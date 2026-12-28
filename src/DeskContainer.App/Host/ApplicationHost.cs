using System.ComponentModel;
using System.Diagnostics;
using DeskContainer.App.Components;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost : IDisposable, IGroupWindowActions
{
    private const uint DispatchMessage = 0x8002;
    private const uint MouseClickMessage = 0x8005;
    private const uint DesktopChangeMessage = 0x8004;
    private const uint DesktopChangeTimer = 2;
    private const uint DesktopFocusMessage = 0x8007;
    private const uint DesktopForegroundMessage = 0x8008;
    private const uint DragWarmUpTimer = 6;
    private const uint GroupPressTimer = 7;
    private const int GroupPressGraceMs = 120;
    private readonly NativeWindow _window;
    private readonly ComponentSlot _island;
    private event Action? ForegroundChanged;
    private NativeWindow? _menuWindow;
    private Process? _settingsProcess;
    private int? _transparencyPreview;
    private readonly WindowSynchronizationContext _context;
    private readonly ShellDispatcher _shell = new();
    private readonly GroupItemCatalog _catalog;
    private readonly Dictionary<uint, DesktopIconFont> _itemFonts = [];
    private double _desktopIconSize = 48;
    private AppSettings _settings;
    private GroupAppearanceSettings _appearance;
    private bool _light;
    private DateTime _settingsWriteTime;
    private readonly LayoutStore _store;
    private readonly object _layoutSaveGate = new();
    private byte[]? _pendingLayoutBytes;
    private bool _layoutSaveRunning;
    private Task _layoutSaveTask = Task.CompletedTask;
    private readonly OleApartment _ole = new();
    private DesktopChangeSubscription? _changes;
    private MouseClickSubscription? _mouseClicks;
    private readonly List<(string OldName, string NewName)> _renames = [];
    private readonly CancellationTokenSource _sessionEnding = new();
    private readonly List<GroupWindow> _groups = [];
    private DesktopLayout _layout = new();
    private IReadOnlyList<LayoutMonitor> _monitors = [];
    private readonly Dictionary<Guid, LayoutMonitor> _placementReferences = [];
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");
    private readonly bool _startedAtSignIn;
    private nint _desktopRoot;
    private bool _resetShell, _refreshDisplays, _checkSettingsChange, _syncMenuTheme, _menuOpen, _closing;
    private bool _trayInstalled, _operationRunning, _dragWarmedUp;
    private GroupWindow? _pendingGroupPress;
    private Win32.Point _pendingGroupPressPoint;
    private long _pendingGroupPressDue;
    private bool _groupPressTimerRunning;
    private bool _closeRequested;
    private string _status = "就绪";
    public nint Handle => _window.Handle;
    public bool Busy => _operationRunning || _desktopDragging || _desktopPress is not null || _groups.Any(group => group.IsManipulating);
    public bool ReadOnly => _store.ReadOnly;
    public bool CanEdit => !Busy && !ReadOnly && !_closing && !_closeRequested && !_resetShell &&
        ((!_takeoverRequested && _takeoverRead is null) || TakeoverCanInteract);

    public ApplicationHost(LayoutStore? store = null, AppSettings? settings = null, bool startedAtSignIn = false)
    {
        _island = new(new IslandComponent(() => _mouseClicks, () => _light,
            handler => ForegroundChanged += handler, handler => ForegroundChanged -= handler));
        _startedAtSignIn = startedAtSignIn;
        _settings = settings ?? new AppSettings();
        _appearance = _settings.ResolveAppearance();
        _light = _appearance.IsLight(DesktopAppearance.IsSystemLight);
        SyncMenuTheme(force: true);
        _settingsWriteTime = File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName));
        _store = store ?? new LayoutStore();
        _catalog = new GroupItemCatalog(_shell);
        _window = new NativeWindow("DeskContainer", 0, 0x80, new(0, 0, 0, 0), 0, Procedure, AppLog.WindowProcedureFailed);
        DesktopRendering.Initialize();
        _context = new WindowSynchronizationContext(Handle, DispatchMessage);
        SynchronizationContext.SetSynchronizationContext(_context);
    }

    public void Run(string? settingsNotice = null)
    {
        _layout = _store.Load();
        if (!ReadOnly) ApplyGroupPreferences(_settings);
        ActivateDisplays(DesktopCoordinates.GetMonitors().Select(LayoutCoordinates.ToLayout).ToArray());
        RebuildGroups();
        try { _mouseClicks = new MouseClickSubscription(Handle, MouseClickMessage, DesktopForegroundMessage); }
        catch (Win32Exception exception) { AppLog.Write("WARN", "无法注册分组外点击通知。", exception); }
        SetTray(0);
        Win32.AddClipboardFormatListener(Handle);
        ApplyIslandSettings(_settings.ResolveIsland());
        if (settingsNotice is not null) SetStatus(settingsNotice, notify: true);
        Win32.SetTimer(Handle, 1, 1000, 0);
        ReconnectDesktop();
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
            if (_menuOpen) Win32.EndMenu();
            foreach (var layer in _desktopLayers) layer.Hide();
            _trayInstalled = false;
            SetTray(0);
            _resetShell = true;
            _nextShellConnect = 0;
            _refreshDisplays = true;
            return 0;
        }
        switch (message)
        {
            case DesktopFocusMessage:
                if (!_closing) RedrawDesktop();
                return 0;
            case DesktopForegroundMessage:
                if (!_closing) ForegroundChanged?.Invoke();
                if (!_closing && !_resetShell && !_menuOpen)
                {
                    if (lp != _desktopFocus && lp != _desktopRoot && lp != Win32.GetShellWindow() &&
                        !_groups.Any(group => group.Handle == lp)) DismissGroupOverlay();
                    if ((_takeoverRead is null || _takeoverActive) && (lp == _desktopRoot || lp == Win32.GetShellWindow()))
                        PlaceGroupsAboveDesktop();
                }
                return 0;
            case 0x031D: // WM_CLIPBOARDUPDATE
                if (!_desktopClipboard.IsCurrent) ClearDesktopCut();
                return 0;
            case MouseClickMessage:
                nint clickedRoot = Win32.GetAncestor(lp, 2);
                if ((uint)wp == 0x0201) WatchGroupPress(lp);
                if (_overlayCandidate is { } overlay && clickedRoot != overlay.Handle) DismissGroupOverlay();
                foreach (var group in _groups)
                    if (group.Handle != clickedRoot) group.ClearSelection();
                // The hook can hit the layer's input child before DesktopPress starts the gesture.
                if (!_desktopLayers.Any(layer => layer.Handle == clickedRoot) && _desktopPress is null &&
                    !_desktopDragging && !_menuOpen && (_desktopSelection.Focus is not null || _desktopSelection.HasSelection))
                {
                    _desktopSelection.Clear();
                    RedrawDesktop();
                }
                return 0;
            case GroupEscapeMessage:
                if (_overlayCandidate is { IsTemporaryExpanded: true }) DismissGroupOverlay();
                return 0;
            case GroupPointerLeaveMessage:
                _mouseClicks?.AcknowledgePointerLeave(lp);
                if (_overlayCandidate is { } pointerGroup && pointerGroup.Handle == lp) GroupPointerLeft(pointerGroup);
                return 0;
            case GroupFrameMessage:
                try { TickGroupAnimations(); }
                finally { _groupFrameTimer?.AcknowledgeFrame(); }
                return 0;
            case DispatchMessage: _context.Dispatch(); return 0;
            case DesktopAppearance.TransparencyPreviewMessage:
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
            case DesktopChangeMessage:
                if (_changes?.TryReadDesktopChange(wp, lp, out var desktopRename, out string? changedItem) != true) return 0;
                if (desktopRename is { } rename &&
                    (DesktopTakeoverLayout.Find(_layout, rename.OldName) is not null ||
                     _layout.Groups.Any(group => DesktopTakeoverLayout.ReferenceMembers(group)
                         .Contains(rename.OldName, StringComparer.OrdinalIgnoreCase)) ||
                     _renames.Any(pending => string.Equals(pending.NewName, rename.OldName, StringComparison.OrdinalIgnoreCase))))
                    QueueDesktopRename(rename.OldName, rename.NewName);
                if (_takeoverRequested && !_closeRequested)
                {
                    if (desktopRename is null && changedItem is null && Environment.TickCount64 < _ignoreGenericRefreshUntil)
                        return 0;
                    if (desktopRename is { } names)
                    {
                        _changedDesktopItems.Add(names.OldName);
                        _changedDesktopItems.Add(names.NewName);
                    }
                    else if (changedItem is not null) _changedDesktopItems.Add(changedItem);
                    else _desktopNeedsFullRead = true;
                    Win32.SetTimer(Handle, DesktopChangeTimer, 150, 0);
                }
                return 0;
            case 0x0113 when wp == DesktopCaptureTimer:
                TickDesktopCapture();
                return 0;
            case 0x0113 when wp == GroupFallbackTimer:
                TickGroupAnimations();
                return 0;
            case 0x0113 when wp == GroupPressTimer:
                TickGroupPress();
                return 0;
            case 0x0113 when wp == DragWarmUpTimer:
                Win32.KillTimer(Handle, DragWarmUpTimer);
                if (!Busy && !_menuOpen && !_closing)
                {
                    try
                    {
                        DesktopShellSession.WarmUpDesktopFolder();
                        ShellDragImage.WarmUp();
                    }
                    catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                        System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        AppLog.Write("WARN", "拖放预热失败。", error);
                    }
                }
                return 0;
            case 0x0113 when wp == DesktopChangeTimer:
                if (!Busy && !_menuOpen)
                {
                    Win32.KillTimer(Handle, DesktopChangeTimer);
                    _nextTakeoverRead = 0;
                    TickTakeover(fromNotification: true);
                }
                return 0;
            case 0x0113:
                if (_closeRequested) { TryClose(); return 0; }
                if (!_trayInstalled) SetTray(0);
                TickTakeover();
                if (!Busy && !_menuOpen) RefreshSettings();
                if (_syncMenuTheme && !_menuOpen) SyncMenuTheme();
                if (_renames.Count > 0 && !Busy && !ReadOnly && !_takeoverRequested && !_resetShell) ApplyRenames();
                if (_refreshDisplays && !Busy && !_menuOpen) { _refreshDisplays = false; _checkSettingsChange = false; RefreshDisplays(forceLayout: true); }
                else if (_checkSettingsChange && !Busy && !_menuOpen) { _checkSettingsChange = false; RefreshDisplays(forceLayout: false); }
                TryConnectDesktop();
                if (!_menuOpen && !Busy && !_resetShell)
                {
                    PlaceGroupsAboveDesktop();
                    ApplyDesktopZoom();
                }
                return 0;
            case 0x007E: _refreshDisplays = true; return 0;
            case 0x001A:
                _checkSettingsChange = true;
                if (lp == 0 || DesktopAppearance.IsImmersiveColorSetChange(lp)) _syncMenuTheme = true;
                return 0;
            case 0x031A:
                _syncMenuTheme = true;
                return 0;
            case 0x0010:
                _closeRequested = true;
                if (_menuOpen) Win32.EndMenu();
                PauseTakeover();
                TryClose();
                return 0;
            case 0x0011: return 1; // WM_QUERYENDSESSION
            case 0x0016:
                if (wp != 0)
                {
                    _closing = true;
                    _sessionEnding.Cancel();
                    FlushPendingLayoutSave();
                    if ((_takeoverWatch ?? _startingTakeoverWatch) is { } watch && !watch.StopForSessionEnd())
                        AppLog.Write("WARN", "会话结束前尚未确认桌面恢复，恢复进程将继续交还。");
                    Win32.PostQuitMessage(0);
                }
                return 0;
        }
        return null;
    }

    private void QueueDesktopRename(string oldName, string newName)
    {
        if (_renames.Any(rename => DesktopNames.Equals(rename.OldName, oldName) &&
            string.Equals(rename.NewName, newName, StringComparison.Ordinal))) return;
        int previous = _renames.FindLastIndex(rename => DesktopNames.Equals(rename.NewName, oldName));
        if (previous >= 0) _renames[previous] = (_renames[previous].OldName, newName);
        else _renames.Add((oldName, newName));
    }

    private async Task ConnectShell()
    {
        bool recoverPending = _takeoverWatch is null;
        var (root, size) = await _shell.Invoke(session =>
        {
            var view = session.ReadIconViewState()
                ?? throw new InvalidOperationException("Explorer 桌面图标视图尚未就绪。");
            if (recoverPending && !DesktopTakeoverWatch.RecoverPending(view))
                throw new InvalidOperationException("桌面图标恢复记录等待重新核对。");
            return (Win32.GetAncestor(view.ViewWindow, 2), session.ReadIconSizeDip());
        });
        _desktopRoot = root;
        if (size is double iconSize) SetDesktopIconSize(iconSize);
        var changes = new DesktopChangeSubscription(Handle, DesktopChangeMessage);
        _changes?.Dispose();
        _changes = changes;
        PlaceGroupsAboveDesktop();
        _takeoverRequested = !ReadOnly && _store.Notice is null;
    }

    private void SetDesktopIconSize(double iconSize)
    {
        if (_desktopIconSize == iconSize) return;
        _desktopIconSize = iconSize;
        RefreshGroupMetrics();
    }

    private void RefreshGroupMetrics()
    {
        foreach (var group in _groups) group.RefreshItemGrid();
        if (_groups.Any(group => group.ExpandedBounds.Width < group.MinimumSize.X ||
            group.ExpandedBounds.Height < group.MinimumSize.Y)) ArrangeGroups();
    }

    public GroupItemGrid.Metrics GetItemGridMetrics(uint dpi) =>
        GroupItemGrid.Metrics.Create(_desktopIconSize, dpi, GetItemFont(dpi));

    private DesktopIconFont GetItemFont(uint dpi)
    {
        if (!_itemFonts.TryGetValue(dpi, out var font))
        {
            font = new DesktopIconFont(dpi);
            _itemFonts.Add(dpi, font);
        }
        return font;
    }

    private bool PlaceGroupsAboveDesktop()
    {
        nint below = _desktopRoot;
        bool placed = true;
        foreach (var layer in _desktopLayers)
        {
            if (layer.PlaceAbove(below)) below = layer.Handle;
            else placed = false;
        }
        if (_layout.HideLooseIcons && _takeoverRequested)
        {
            foreach (var group in _groups) Win32.ShowWindow(group.Handle, 0);
            return placed;
        }
        for (int index = _groups.Count - 1; index >= 0; index--)
        {
            var group = _groups[index];
            if (group == _stackFront) continue;
            if (group.PlaceAboveDesktop(below)) below = group.Handle;
        }
        _stackFront?.PlaceAboveDesktop(below);
        return placed;
    }

    internal void RequestDesktopDisplayRefresh() => _refreshDisplays = true;

    private bool RefreshItemFontsIfChanged()
    {
        bool changed = false;
        foreach (uint dpi in _itemFonts.Keys.ToArray())
        {
            var latest = new DesktopIconFont(dpi);
            if (_itemFonts[dpi].Matches(latest)) continue;
            _itemFonts[dpi] = latest;
            changed = true;
        }
        return changed;
    }

    private void ActivateDisplays(LayoutMonitor[] monitors)
    {
        if (!DisplayLayoutMemory.ValidMonitors(monitors))
        {
            _refreshDisplays = true;
            if (_monitors.Count == 0) _monitors = monitors;
            return;
        }

        if (ReadOnly || _layout.DisplayMemory is { } memory && DisplayLayoutMemory.Matches(memory.Active, monitors))
        {
            _monitors = monitors;
            return;
        }

        var next = LayoutStore.Copy(_layout);
        DisplayLayoutMemory.Activate(next, monitors, (window, monitor) => MinimumFor(window.Anchor, window.Tabs, monitor),
            _settings.EnableCollapse, _settings.GroupSnap.GapDip);
        _monitors = monitors;
        _placementReferences.Clear();
        _layout = next;
        QueueLayoutSave(next);
        if (_groups.Count == 0) return;
        var windows = GroupTabs.Windows(next).ToDictionary(window => window.Anchor.Id);
        foreach (var group in _groups) group.UpdateLayout(windows[group.Anchor.Id]);
    }

    private void RefreshDisplays(bool forceLayout)
    {
        try
        {
            var monitors = DesktopCoordinates.GetMonitors().Select(LayoutCoordinates.ToLayout).ToArray();
            bool monitorsChanged = !monitors.SequenceEqual(_monitors);
            bool fontsChanged = RefreshItemFontsIfChanged();
            if (!forceLayout && !monitorsChanged && !fontsChanged) return;

            if (monitorsChanged || forceLayout)
            {
                uint previousMaxDpi = _monitors.Count == 0 ? 96 : _monitors.Max(monitor => monitor.Dpi);
                uint currentMaxDpi = monitors.Length == 0 ? 96 : monitors.Max(monitor => monitor.Dpi);
                ActivateDisplays(monitors);
                ArrangeGroups(refreshDisplay: true);
                if (_takeoverActive)
                {
                    bool needsVisualReload = currentMaxDpi != previousMaxDpi ||
                        monitors.Any(m => !_looseCatalogs.ContainsKey(GetLooseIconMetrics(m.Dpi).Geometry.IconSize));
                    if (needsVisualReload)
                    {
                        RunOperation(async () =>
                        {
                            try { await RefreshTakeover(reload: false); }
                            catch (Exception error) when (error is DesktopShellException or InvalidOperationException or TimeoutException)
                            {
                                await SuspendTakeoverAndRetry(error);
                            }
                        }, allowReadOnly: true);
                    }
                    else
                    {
                        if (fontsChanged)
                            foreach (var layer in _desktopLayers) layer.InvalidateCells();
                        RenderDesktopLayers();
                        PlaceGroupsAboveDesktop();
                    }
                }
                return;
            }

            RefreshGroupMetrics();
            if (_takeoverActive)
            {
                foreach (var layer in _desktopLayers) layer.InvalidateCells();
                RedrawDesktop();
            }
        }
        catch (Exception exception) { SetStatus(exception.Message, exception: exception); }
    }

    private void ApplyGroupPreferences(AppSettings settings)
    {
        DesktopLayout? next = null;
        for (int index = 0; index < _layout.Groups.Count; index++)
        {
            var group = _layout.Groups[index];
            if (!settings.Groups.TryGetValue(group.Id, out var preferences) ||
                group.Title == preferences.Title) continue;
            next ??= LayoutStore.Copy(_layout);
            next.Groups[index].Title = preferences.Title;
        }
        if (next is not null)
        {
            FlushPendingLayoutSave();
            _store.Save(next);
            _layout = next;
            if (_groups.Count > 0) ApplyCommittedLayout(next);
        }
    }

    private void ApplyIslandSettings(IslandSettings settings)
    {
        try
        {
            if (_island.SetEnabled(settings.Enabled) is IslandWindow window)
            {
                window.SetTheme(_light);
                window.SetMaterial(settings.Material);
            }
        }
        catch (Exception error)
        {
            SetStatus("无法应用灵动岛设置，请在设置中重新开关灵动岛。", notify: true, exception: error);
        }
    }

    private void RefreshSettings()
    {
        if (_settingsProcess is { HasExited: true })
        {
            bool restart = _settingsProcess.ExitCode == DesktopAppearance.RestartSettingsExitCode;
            _settingsProcess.Dispose();
            CrashDiagnostics.StampDumps();
            _settingsProcess = null;
            SetTransparencyPreview(null);
            if (restart) OpenSettings(showGeneral: true);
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
            bool styleChanged = settings.ResolveAppearance().IconStyle != _appearance.IconStyle;
            if (styleChanged && Busy) return;
            bool collapseChanged = settings.EnableCollapse != _settings.EnableCollapse;
            _settings = settings;
            _appearance = settings.ResolveAppearance();
            _settingsWriteTime = writeTime;
            _light = _appearance.IsLight(DesktopAppearance.IsSystemLight);
            ApplyIslandSettings(settings.ResolveIsland());
            if (collapseChanged)
            {
                _overlayCandidate = null;
                _stackFront = null;
                _coveredGroups.Clear();
                WatchGroupEscape(false);
            }
            foreach (var group in _groups)
            {
                group.ConfigureCollapse(settings.EnableCollapse, settings.CollapseAnimationSpeed);
                group.SetAppearance(_appearance, _light);
            }
            if (collapseChanged)
            {
                ArrangeGroups();
                PlaceGroupsAboveDesktop();
            }
            if (styleChanged) RunOperation(() => RefreshItems(), allowReadOnly: true);
            return;
        }
        bool light = _appearance.IsLight(DesktopAppearance.IsSystemLight);
        if (light == _light) return;
        _light = light;
        if (_island.Instance is IslandWindow island) island.SetTheme(light);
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
            if (next.Groups.Any(group => group.IsMovedItem(rename.NewName))) continue;
            if (DesktopTakeoverLayout.Find(next, rename.OldName) is { } placement &&
                DesktopTakeoverLayout.Find(next, rename.NewName) is null)
            {
                next.DesktopIcons.Remove(placement);
                DesktopTakeoverLayout.Put(next, placement with { ParsingName = rename.NewName });
            }
            foreach (var group in next.Groups)
                for (int index = 0; index < group.Members.Count; index++)
                    if (!group.IsMovedItem(rename.OldName) && string.Equals(group.Members[index], rename.OldName, StringComparison.OrdinalIgnoreCase))
                        group.Members[index] = rename.NewName;
        }
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in next.Groups) group.Members.RemoveAll(member => !identities.Add(member));
        Commit(next);
        _renames.Clear();
        await RefreshItems();
        AppLog.Write("INFO", "分组成员重命名已同步。");
    }, notifyErrors: false);

    private LayoutMonitor MonitorFor(DesktopGroup group) => GroupPlacement.MonitorFor(group, _monitors);

    public GroupSnap CreateGroupSnap(GroupWindow source) =>
        new(_groups.Where(group => group != source).Select(group => group.RestingBounds.ToLayout()).ToArray(),
            _monitors, _settings.GroupSnap);

    public void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical)
    {
        long now = Environment.TickCount64;
        int neighbor = 0;
        // Work area edges only light up the moving window.
        EdgeGlow? sourceHorizontal = horizontal?.Edge, sourceVertical = vertical?.Edge;
        foreach (var group in _groups)
        {
            if (group == source) continue;
            EdgeGlow? horizontalEdge = null, verticalEdge = null;
            if (horizontal is { } x && x.NeighborIndex == neighbor)
            {
                sourceHorizontal = x.Edge with { Partner = group.Anchor.Id };
                horizontalEdge = x.Edge.Opposite with { Partner = source.Anchor.Id };
            }
            if (vertical is { } y && y.NeighborIndex == neighbor)
            {
                sourceVertical = y.Edge with { Partner = group.Anchor.Id };
                verticalEdge = y.Edge.Opposite with { Partner = source.Anchor.Id };
            }
            group.SetSnapGlow(horizontalEdge, verticalEdge, now);
            neighbor++;
        }
        source.SetSnapGlow(sourceHorizontal, sourceVertical, now);
    }

    private GridPoint MinimumFor(DesktopGroup group, IReadOnlyList<DesktopGroup>? tabs, LayoutMonitor monitor)
    {
        bool hasMembers = (tabs ?? new[] { group }).Any(tab => DesktopTakeoverLayout.ReferenceMembers(tab).Any());
        return GetItemGridMetrics(monitor.Dpi).Geometry.MinimumSize(hasMembers ? 1 : 0,
            value => LayoutScale.ToPixels(value, monitor.Dpi));
    }

    private Win32.Rect BoundsFor(DesktopGroup group, IReadOnlyList<DesktopGroup>? tabs = null)
    {
        var monitor = MonitorFor(group);
        return GroupPlacement.RestoreBounds(group, monitor, MinimumFor(group, tabs, monitor), _settings.EnableCollapse).ToWin32();
    }

    private Dictionary<Guid, LayoutRect> PlanGroups(IEnumerable<GroupWindowLayout> windows)
    {
        var plan = new Dictionary<Guid, LayoutRect>();
        foreach (var batch in windows.GroupBy(window => MonitorFor(window.Anchor)))
        {
            var monitor = batch.Key;
            var inputs = batch.Select(window =>
            {
                var group = window.Anchor;
                _placementReferences.TryAdd(group.Id, monitor);
                return new GroupPlacementInput(group, _placementReferences[group.Id], MinimumFor(group, window.Tabs, monitor));
            }).ToArray();
            foreach (var entry in AdaptiveGroupLayout.Arrange(inputs, monitor, _settings.EnableCollapse, _settings.GroupSnap.GapDip))
                plan.Add(entry.Key, entry.Value);
        }
        return plan;
    }

    private void ArrangeGroups(bool refreshDisplay = false)
    {
        var plan = PlanGroups(GroupTabs.Windows(_layout));
        foreach (var group in _groups)
        {
            if (group.IsManipulating)
            {
                _refreshDisplays = true;
                continue;
            }
            var bounds = plan[group.Anchor.Id].ToWin32();
            if (refreshDisplay) group.RefreshDisplay(bounds, MonitorFor(group.Anchor).Dpi);
            else group.SetBounds(bounds);
        }
        if (_overlayCandidate is not null || _stackFront is not null) RefreshGroupOverlap();
    }

    private void RebuildGroups(bool refreshDesktop = true)
    {
        _overlayCandidate = _stackFront = null;
        _coveredGroups.Clear();
        WatchGroupEscape(false);
        foreach (var group in _groups) group.Dispose();
        _groups.Clear();
        ClearItemFonts();
        ApplyCommittedLayout(_layout, refreshDesktop);
    }

    private void ClearItemFonts() => _itemFonts.Clear();

    private async void RunOperation(Func<Task> operation, bool notifyErrors = true, bool allowReadOnly = false, bool invalidateGroups = true)
    {
        if (Busy || _closing || _closeRequested) return;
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
            if (invalidateGroups)
                foreach (var group in _groups) group.Invalidate();
            if (_closeRequested) TryClose();
            else if (_renameNewItem is { } item && _takeoverActive)
            {
                _renameNewItem = null;
                _context.Post(_ => { if (CanEdit && _takeoverRead?.Items.ContainsKey(item) == true) RenameDesktopFile(item); }, null);
            }
        }
    }

    private async void TryClose()
    {
        if (_closing || _operationRunning || _desktopDragging || _menuOpen ||
            _activePastes.Count != 0 || _activeDesktopDrops != 0) return;
        _closing = true;
        try { await StopTakeover(); }
        catch (Exception error) { AppLog.Write("WARN", "退出前尚未确认桌面恢复，恢复进程将继续交还。", error); }
        finally
        {
            FlushPendingLayoutSave();
            Win32.PostQuitMessage(0);
        }
    }

    public void ShowGroupMenu(GroupWindow target) => ShowMenu(target);

    public void RenameGroup(Guid groupId, Win32.Rect anchor)
    {
        if (!CanEdit || _menuOpen || _layout.Groups.FirstOrDefault(group => group.Id == groupId) is not { } group) return;
        RunOperation(() =>
        {
            if (GroupTitleDialog.Show(group.Title, _light, anchor) is { } title && !string.Equals(title, group.Title, StringComparison.Ordinal))
            {
                AppSettingsStore.Update(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName),
                    current => current.WithGroupTitle(groupId, title));
                RefreshSettings();
            }
            return Task.CompletedTask;
        });
    }

    private void ShowMenu(GroupWindow? target)
    {
        if (_menuOpen || _closing) return;
        _menuOpen = true;
        nint menu = 0;
        try
        {
            menu = Win32.CreatePopupMenu();
            if (menu == 0) throw new InvalidOperationException("无法创建菜单。");
            var actions = new Dictionary<uint, Action>();
            uint command = 1;
            void Item(string label, Action action, bool enabled = true)
            {
                uint id = command++;
                Win32.AppendMenu(menu, enabled ? 0u : 1u, id, label);
                actions.Add(id, action);
            }
            bool editable = CanEdit;
            if (target is null)
            {
                Win32.AppendMenu(menu, 1, 0, Busy ? "正在处理桌面操作…" : _status);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("创建分组", CreateGroup, editable);
                if (!_takeoverActive) Item("重新连接桌面", ReconnectDesktop, !Busy && !ReadOnly);
                if (_takeoverActive && _takeoverRead is not null)
                    Item("检查未找到的布局图标…", () => RunOperation(ReviewMissing), editable);
                Item("设置…", OpenSettings);
                Item("恢复布局", () => RunOperation(RestoreLayout, allowReadOnly: true), !Busy && _groups.Count > 0);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("退出", () => Win32.PostMessage(Handle, 0x10, 0, 0), !Busy);
            }
            else
            {
                int visibleCount = VisibleMembers(target.Group).Count;
                if (target.CanCollapse)
                {
                    if (target.IsCollapsed)
                        Item("临时展开", target.TemporarilyExpand, editable);
                    if (target.Anchor.IsCollapsed)
                        Item("固定展开", () => SaveGroupCollapse(target, collapsed: false), editable);
                    if (!target.IsCollapsed)
                        Item("折叠为标题栏", () =>
                        {
                            if (target.IsTemporaryExpanded) target.DismissTemporaryExpansion();
                            else SaveGroupCollapse(target, collapsed: true);
                        }, target.IsTemporaryExpanded || editable);
                    Win32.AppendMenu(menu, 0x800, 0, null);
                }
                Item("紧凑包裹图标", () => RunOperation(() => CompactGroup(target)), editable && visibleCount > 0);
                Item("按名称排序", () => RunOperation(() => SortGroup(target)), editable && visibleCount > 1);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("设置…", OpenSettings);
                Win32.AppendMenu(menu, 0x800, 0, null);
                Item("移除分组", () => RemoveGroup(target), editable);
            }
            Win32.GetCursorPos(out var cursor);
            // Activating the host would also raise the desktop groups it owns.
            nint menuOwner = MenuWindow.Handle;
            SyncMenuTheme();
            Win32.SetForegroundWindow(menuOwner);
            uint chosen = Win32.TrackPopupMenu(menu, 0x102, cursor.X, cursor.Y, 0, menuOwner, 0);
            Win32.PostMessage(menuOwner, 0, 0, 0);
            if (actions.TryGetValue(chosen, out var action)) action();
        }
        catch (Exception exception) { SetStatus(exception.Message, notify: true, exception: exception); }
        finally
        {
            if (menu != 0) Win32.DestroyMenu(menu);
            _menuOpen = false;
            if (_overlayCandidate is { } overlay) GroupPointerLeft(overlay);
        }
    }

    private void OpenSettings() => OpenSettings(showGeneral: false);

    private void OpenSettings(bool showGeneral)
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

        FlushPendingLayoutSave();
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName));
        startInfo.ArgumentList.Add(Path.Combine(_store.DataDirectory, "layout.json"));
        startInfo.ArgumentList.Add(Handle.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (showGeneral) startInfo.ArgumentList.Add("--general");
        _settingsProcess = Process.Start(startInfo);
    }

    private void CreateGroup() => RunOperation(() =>
    {
        if (_layout.Groups.Count >= 100) throw new InvalidOperationException("分组数量已达到上限。");
        Win32.GetCursorPos(out var cursor);
        var next = LayoutStore.Copy(_layout);
        next.Groups.Add(GroupPlacement.Create(next.Groups.Count, _settings.NewGroup, cursor.ToLayout(), _monitors));
        Commit(next);
        SetStatus("分组已创建。拖入桌面图标即可加入分组。");
        return Task.CompletedTask;
    });

    private async Task AddMembers(Guid targetId, string[] selected)
    {
        var read = _takeoverRead;
        if (read is null || selected.Any(name => !read.Items.ContainsKey(name))) read = await ReadTakeover();
        string[] allowed = selected.Where(read.Items.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (allowed.Length == 0) throw new InvalidOperationException("请选择当前桌面上的图标。");

        var next = LayoutStore.Copy(_layout);
        var group = next.Groups.Single(group => group.Id == targetId);
        foreach (string member in allowed)
        {
            DesktopTakeoverLayout.AddReference(next, group, member);
            if (read.Items.TryGetValue(member, out var item) &&
                (DesktopTakeoverLayout.Find(next, member) is not { } placement || !DesktopTakeoverLayout.SameIdentity(placement, item.Identity)))
                DesktopTakeoverLayout.Put(next, InitialPlacement(item));
        }
        Commit(next);
        await RefreshItems();
        SetStatus("已加入分组。");
    }

    private void Commit(DesktopLayout next, bool refreshDesktop = true)
    {
        if (ReadOnly) throw new InvalidOperationException(_store.Notice);
        ApplyCommittedLayout(next, refreshDesktop);
        QueueLayoutSave(next);
    }

    private void QueueLayoutSave(DesktopLayout next)
    {
        if (ReadOnly) throw new InvalidOperationException(_store.Notice);
        byte[] payload = LayoutStore.SerializeBytes(next);
        lock (_layoutSaveGate)
        {
            _pendingLayoutBytes = payload;
            if (!_layoutSaveRunning)
            {
                _layoutSaveRunning = true;
                _layoutSaveTask = Task.Run(DrainLayoutSaves);
            }
        }
    }

    private void DrainLayoutSaves()
    {
        while (true)
        {
            byte[]? payload;
            lock (_layoutSaveGate)
            {
                payload = _pendingLayoutBytes;
                _pendingLayoutBytes = null;
                if (payload is null)
                {
                    _layoutSaveRunning = false;
                    return;
                }
            }
            try { _store.SaveBytesWithRetry(payload); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _context.Post(_ => SetStatus($"无法保存布局：{error.Message}", notify: true, exception: error), null);
            }
        }
    }

    private void FlushPendingLayoutSave()
    {
        Task pending;
        lock (_layoutSaveGate) pending = _layoutSaveTask;
        if (pending.IsCompleted) return;
        try
        {
            if (!pending.Wait(TimeSpan.FromSeconds(5)))
                AppLog.Write("WARN", "等待后台布局保存超时。");
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", "后台布局保存失败。", error);
        }
    }

    private void ApplyCommittedLayout(DesktopLayout next, bool refreshDesktop = true)
    {
        _layout = next;
        var pendingGroups = GroupTabs.Windows(next).ToDictionary(window => window.Anchor.Id);
        foreach (var id in _placementReferences.Keys.Where(id => !pendingGroups.ContainsKey(id)).ToArray())
            _placementReferences.Remove(id);
        bool needsLayout = false;
        for (int index = _groups.Count - 1; index >= 0; index--)
        {
            var window = _groups[index];
            if (!pendingGroups.Remove(window.Anchor.Id, out var layout))
            {
                _groups.RemoveAt(index);
                window.Dispose();
                continue;
            }

            bool wasEmpty = !DesktopTakeoverLayout.ReferenceMembers(window.Group).Any();
            bool anchorMoved = window.Anchor.MonitorId != layout.Anchor.MonitorId ||
                window.Anchor.X != layout.Anchor.X || window.Anchor.Y != layout.Anchor.Y ||
                window.Anchor.Width != layout.Anchor.Width || window.Anchor.Height != layout.Anchor.Height;
            window.UpdateLayout(layout);
            if (anchorMoved) _placementReferences[layout.Anchor.Id] = MonitorFor(layout.Anchor);
            needsLayout |= anchorMoved || (wasEmpty && DesktopTakeoverLayout.ReferenceMembers(layout.Active).Any() &&
                (window.ExpandedBounds.Width < window.MinimumSize.X || window.ExpandedBounds.Height < window.MinimumSize.Y));
        }

        int existingCount = _groups.Count;
        if (pendingGroups.Count > 0 || needsLayout)
        {
            var plan = PlanGroups(GroupTabs.Windows(next));
            foreach (var group in _groups)
                if (!group.IsManipulating) group.SetBounds(plan[group.Anchor.Id].ToWin32());
            foreach (var layout in pendingGroups.Values)
            {
                var window = new GroupWindow(this, Handle, layout, plan[layout.Anchor.Id].ToWin32(), _appearance, _light);
                window.ConfigureCollapse(_settings.EnableCollapse, _settings.CollapseAnimationSpeed);
                window.SetTransparencyPreview(_transparencyPreview);
                _groups.Add(window);
            }
        }
        if (refreshDesktop && _takeoverActive) RenderDesktopLayers();
        if (_groups.Count != existingCount) PlaceGroupsAboveDesktop();
        if (_overlayCandidate is not null || _stackFront is not null) RefreshGroupOverlap();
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
        try { _island.Dispose(); }
        catch (Exception error) { AppLog.Write("WARN", "关闭灵动岛失败。", error); }
        _closing = true;
        _settingsProcess?.Dispose();
        _mouseClicks?.Dispose();
        _groupFrameTimer?.Dispose();
        Win32.KillTimer(Handle, GroupFallbackTimer);
        Win32.RemoveClipboardFormatListener(Handle);
        Win32.KillTimer(Handle, 1);
        Win32.KillTimer(Handle, DesktopChangeTimer);
        Win32.KillTimer(Handle, DragWarmUpTimer);
        _takeoverWatch?.Dispose();
        ClearDesktopLayers();
        _changes?.Dispose();
        SetTray(2);
        foreach (var group in _groups) group.Dispose();
        ClearItemFonts();
        _desktopClipboard.Dispose();
        _catalog.Dispose();
        _shell.Dispose();
        FlushPendingLayoutSave();
        SynchronizationContext.SetSynchronizationContext(null);
        _menuWindow?.Dispose();
        _window.Dispose();
        _ole.Dispose();
        _sessionEnding.Dispose();
    }
}
