using System.Diagnostics;
using DeskContainer.Core.DynamicIsland;
using DeskContainer.Windows;
using DeskContainer.Windows.DynamicIsland;

namespace DeskContainer.App.DynamicIsland;

internal sealed class DynamicIslandController : IAsyncDisposable
{
    private const int WakeHotKeyId = 0x4449;
    private const uint OcclusionChangedMessage = 0x8101;
    private const uint AltStateChangedMessage = 0x8102;
    private const uint FrameTickMessage = 0x8104;
    private const uint CountdownTimerId = 41;
    private const uint PointerWatchdogTimerId = 43;
    private const int PointerPollIntervalMs = 16;
    private const int ExpandedLeaveDebounceMs = 200;
    private static readonly long ExpandedLeaveDebounceTicks =
        Stopwatch.Frequency * ExpandedLeaveDebounceMs / 1000;

    private readonly NativeWindow _messageWindow;
    private readonly IslandSurfaceHost _surfaceHost;
    private readonly DynamicIslandKernel _kernel;
    private readonly DynamicIslandCompositionFrame _frame;
    private readonly ForegroundOcclusionMonitor _occlusionMonitor;
    private readonly IslandInputMonitor? _inputMonitor;
    private readonly WindowFrameTimer? _frameTimer;
    private readonly Func<nint, bool> _isIgnoredWindow;

    private MonitorGeometry _monitor;
    private DynamicIslandSettings _settings;
    private IslandThemeTokens _tokens;
    private long _lastFrameTimestamp;
    private bool _frameTimerRunning;
    private bool _countdownTimerRunning;
    private bool _pointerWatchdogRunning;
    private long _expandedLeaveDeadlineTimestamp;
    private bool _hotKeyRegistered;
    private bool _disposed;
    private string? _hoveredHitId;
    private string? _pressedHitId;
    private string? _pressedView;
    private const uint FrameFallbackTimerId = 42;

    public bool IsEnabled => _settings.Enabled;
    public int FocusQueueCount => _kernel.FocusQueueCount;
    public nint VisualHandle => _surfaceHost.VisualHandle;
    public nint InteractionHandle => _surfaceHost.InteractionHandle;

    public DynamicIslandController(
        DynamicIslandSettings initialSettings,
        SynchronizationContext uiContext,
        string catalogDirectory,
        Func<nint, bool> isIgnoredWindow)
    {
        _settings = initialSettings;
        _isIgnoredWindow = isIgnoredWindow;
        _monitor = IslandWindowInterop.GetPrimaryMonitor();
        _tokens = ResolveTokens(initialSettings);

        _messageWindow = new NativeWindow(
            "DeskContainer.DynamicIsland.Control",
            0,
            0x80,
            new Win32.Rect(0, 0, 0, 0),
            0,
            ControlProcedure,
            AppLog.WindowProcedureFailed);

        _surfaceHost = new IslandSurfaceHost(
            new Win32.Rect(_monitor.WorkArea.Left, _monitor.WorkArea.Top, 1, 1),
            InteractionProcedure,
            AppLog.WindowProcedureFailed);
        _kernel = new DynamicIslandKernel(DynamicIslandComponentRegistry.Default, uiContext, catalogDirectory);
        _frame = new DynamicIslandCompositionFrame(_surfaceHost, _tokens);
        _occlusionMonitor = new ForegroundOcclusionMonitor(_messageWindow.Handle, OcclusionChangedMessage);

        try
        {
            _inputMonitor = new IslandInputMonitor(_messageWindow.Handle, AltStateChangedMessage);
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", "无法注册灵动岛 Alt 点击穿透监听。", error);
        }

        try
        {
            _frameTimer = new WindowFrameTimer(_messageWindow.Handle, FrameTickMessage);
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", "无法创建灵动岛高精度帧定时器。", error);
        }

        _kernel.StateChanged += () => SyncAndRender();
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
    }

    public async ValueTask StartAsync()
    {
        string hotkeyStatus = RegisterWakeHotKey(_settings.UseFallbackHotkey);
        await _kernel.InitializeAsync(_settings, hotkeyStatus);
        EvaluateForegroundNow();
        SyncAndRender();
    }

    public async ValueTask ApplySettingsAsync(DynamicIslandSettings next)
    {
        bool hotkeyChanged = _settings.UseFallbackHotkey != next.UseFallbackHotkey;
        _settings = next;
        _tokens = ResolveTokens(next);
        _frame.SetTheme(_tokens);

        if (hotkeyChanged)
        {
            string status = RegisterWakeHotKey(next.UseFallbackHotkey);
            _kernel.SetHotkeyStatus(status);
        }

        await _kernel.ApplySettingsAsync(next);
        EvaluateForegroundNow();
        SyncAndRender();
    }

    public void RefreshDisplayAndTheme()
    {
        _monitor = IslandWindowInterop.GetPrimaryMonitor();
        _tokens = ResolveTokens(_settings);
        _frame.SetTheme(_tokens);
        EvaluateForegroundNow();
        SyncAndRender();
    }

    public void ToggleWakeOrSummary()
    {
        if (!_settings.Enabled) return;
        _kernel.TriggerWakeHotkey();
        SyncAndRender();
    }

    public void PushTestNotification()
    {
        if (!_settings.Enabled) return;
        _kernel.PushDiagnosticNotification();
        SyncAndRender();
    }

    private string RegisterWakeHotKey(bool useFallback)
    {
        if (_hotKeyRegistered)
        {
            IslandWindowInterop.UnregisterHotKey(_messageWindow.Handle, WakeHotKeyId);
            _hotKeyRegistered = false;
        }

        uint primaryMods = useFallback
            ? IslandWindowInterop.ModControl | IslandWindowInterop.ModAlt | IslandWindowInterop.ModNoRepeat
            : IslandWindowInterop.ModAlt | IslandWindowInterop.ModNoRepeat;
        if (IslandWindowInterop.RegisterHotKey(_messageWindow.Handle, WakeHotKeyId, primaryMods, IslandWindowInterop.VkSpace) != 0)
        {
            _hotKeyRegistered = true;
            return useFallback ? "Ctrl + Alt + Space" : "Alt + Space";
        }

        uint backupMods = IslandWindowInterop.ModControl | IslandWindowInterop.ModAlt | IslandWindowInterop.ModNoRepeat;
        if (!useFallback && IslandWindowInterop.RegisterHotKey(_messageWindow.Handle, WakeHotKeyId, backupMods, IslandWindowInterop.VkSpace) != 0)
        {
            _hotKeyRegistered = true;
            AppLog.Write("WARN", "Alt + Space 已被占用，已自动回退为 Ctrl + Alt + Space。");
            return "Ctrl + Alt + Space（Alt+Space 已被占用）";
        }

        AppLog.Write("WARN", "无法注册灵动岛唤醒热键。");
        return "未注册（热键被占用）";
    }

    private nint? ControlProcedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case OcclusionChangedMessage:
                ForegroundOcclusionMonitor.AcknowledgeNotification();
                EvaluateForegroundNow();
                return 0;
            case AltStateChangedMessage:
                _kernel.SetAltHeld(wp != 0);
                return 0;
            case IslandWindowInterop.WmHotKey when (int)wp == WakeHotKeyId:
                ToggleWakeOrSummary();
                return 0;
            case 0x0113 when wp == FrameFallbackTimerId:
            case FrameTickMessage:
                try { TickFrame(); }
                finally { _frameTimer?.AcknowledgeFrame(); }
                return 0;
            case 0x0113 when wp == CountdownTimerId:
                _kernel.Tick(50);
                return 0;
            case 0x0113 when wp == PointerWatchdogTimerId:
                EvaluateExpandedLeave();
                return 0;
        }

        return null;
    }

    private nint? InteractionProcedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0200: // WM_MOUSEMOVE
            {
                Win32.TrackMouseLeave(_surfaceHost.InteractionHandle);
                _kernel.SetHovered(true);
                if (_expandedLeaveDeadlineTimestamp != 0)
                {
                    EvaluateExpandedLeave();
                }

                var point = UnpackClientPoint(lp);
                var hit = _frame.HitTest(point);
                string? nextHover = hit is { Kind: IslandHitKind.ActionButton } ? hit.Value.TargetId : null;
                if (!string.Equals(nextHover, _hoveredHitId, StringComparison.Ordinal))
                {
                    _hoveredHitId = nextHover;
                    _frame.SetInteractionHighlight(_hoveredHitId, _pressedHitId);
                    RenderNow();
                }

                return 0;
            }
            case 0x02A3: // WM_MOUSELEAVE
            {
                _kernel.SetHovered(false);
                _hoveredHitId = null;
                _frame.SetInteractionHighlight(null, _pressedHitId);
                if (!EvaluateExpandedLeave())
                {
                    SyncAndRender();
                }

                return 0;
            }
            case 0x0203: // WM_LBUTTONDBLCLK replaces the second down.
            case 0x0201:
            {
                var hit = _frame.HitTest(UnpackClientPoint(lp));
                if (hit is not { Kind: IslandHitKind.ShellBody or IslandHitKind.ActionButton } target) return 0;
                Win32.SetCapture(_surfaceHost.InteractionHandle);
                if (Win32.GetCapture() != _surfaceHost.InteractionHandle) return 0;
                var view = _kernel.ResolveActiveView();
                _pressedView = view.ContentKey;
                _pressedHitId = target.TargetId;
                _frame.SetInteractionHighlight(_hoveredHitId, _pressedHitId);
                _frame.SetPressed(view.Kind == IslandRenderKind.MediaCompact);
                SyncAndRender();
                return 0;
            }
            case 0x0202:
            {
                if (_pressedView is null) return 0;
                var hit = _frame.HitTest(UnpackClientPoint(lp));
                bool matches = _pressedView == _kernel.ResolveActiveView().ContentKey &&
                    Win32.GetCapture() == _surfaceHost.InteractionHandle;
                string? pressed = _pressedHitId;
                CancelPress();
                if (matches && pressed is not null && hit is { Kind: IslandHitKind.ActionButton } && pressed == hit.Value.TargetId)
                    _ = _kernel.HandleInteractionAsync(new IslandInteraction(IslandInteractionKind.ClickAction, TargetId: pressed));
                else if (matches && pressed is null && hit is { Kind: IslandHitKind.ShellBody })
                    _ = _kernel.HandleInteractionAsync(new IslandInteraction(IslandInteractionKind.ToggleExpand));
                SyncAndRender();
                return 0;
            }
            case 0x001F: // WM_CANCELMODE
            case 0x0215: // WM_CAPTURECHANGED
                if (_pressedView is not null)
                {
                    CancelPress();
                    SyncAndRender();
                }
                return 0;
        }

        return null;
    }

    private void CancelPress()
    {
        _pressedView = null;
        _pressedHitId = null;
        _frame.SetInteractionHighlight(_hoveredHitId, null);
        _frame.SetPressed(false);
        if (Win32.GetCapture() == _surfaceHost.InteractionHandle) Win32.ReleaseCapture();
    }

    private void EvaluateForegroundNow()
    {
        if (!_settings.Enabled) return;
        var probe = ForegroundOcclusionMonitor.Probe(_monitor, hwnd =>
            hwnd == _surfaceHost.VisualHandle ||
            hwnd == _surfaceHost.InteractionHandle ||
            hwnd == _messageWindow.Handle ||
            _isIgnoredWindow(hwnd));

        var state = probe.Kind switch
        {
            OcclusionProbeKind.FullscreenQuiet => ForegroundOcclusionState.FullscreenQuiet,
            OcclusionProbeKind.TopOccluded => ForegroundOcclusionState.TopOccluded,
            _ => ForegroundOcclusionState.DesktopSafe,
        };
        _kernel.UpdateForegroundState(state);
    }

    private void SyncAndRender()
    {
        if (_disposed) return;

        if (!_settings.Enabled)
        {
            CancelPress();
            StopTimers();
            _expandedLeaveDeadlineTimestamp = 0;
            _frame.SnapHidden();
            _hoveredHitId = null;
            _frame.SetInteractionHighlight(null, null);
            _kernel.SetHovered(false);
            _surfaceHost.SetVisualBounds(default, visible: false);
            _surfaceHost.UpdateInteraction(default, visible: false, clickThrough: true);
            return;
        }

        var view = _kernel.ResolveActiveView();
        bool visible = view.Kind != IslandRenderKind.Hidden;
        bool ghostPass = visible && (_kernel.IsAltHeld && _settings.EnableAltClickThrough || view.IsGhostClickThrough);

        if (!visible || ghostPass || view.Kind != IslandRenderKind.MediaExpanded)
        {
            _expandedLeaveDeadlineTimestamp = 0;
        }
        if (!visible || ghostPass)
        {
            _kernel.SetHovered(false);
            _hoveredHitId = null;
            _frame.SetInteractionHighlight(null, null);
        }
        if (_pressedView is not null && (ghostPass || !visible || view.ContentKey != _pressedView)) CancelPress();
        if (_kernel.HasActiveNotification && !_countdownTimerRunning)
        {
            Win32.SetTimer(_messageWindow.Handle, CountdownTimerId, 50, 0);
            _countdownTimerRunning = true;
        }
        else if (!_kernel.HasActiveNotification && _countdownTimerRunning)
        {
            Win32.KillTimer(_messageWindow.Handle, CountdownTimerId);
            _countdownTimerRunning = false;
        }

        bool reducedMotion = !DesktopAppearance.ClientAnimationsEnabled;
        _frame.RetargetState(view, visible, ghostPass, reducedMotion);
        RenderNow(view, visible, ghostPass, 0f);
        if (_frame.IsAnimating) EnsureFrameTimer();
        UpdatePointerWatchdog(view, visible, ghostPass);
    }

    // The expanded card closes only after the pointer has stayed outside its target
    // region for a short debounce. Returning within the debounce cancels the pending
    // close; once closing starts, pointer re-entry does nothing — opening is click-only.
    private bool EvaluateExpandedLeave()
    {
        if (_disposed || !_settings.Enabled) return false;

        var view = _kernel.ResolveActiveView();
        if (view.Kind != IslandRenderKind.MediaExpanded)
        {
            _expandedLeaveDeadlineTimestamp = 0;
            return false;
        }

        bool ghostPass = view.IsGhostClickThrough ||
            (_kernel.IsAltHeld && _settings.EnableAltClickThrough);
        if (ghostPass)
        {
            _expandedLeaveDeadlineTimestamp = 0;
            return false;
        }

        if (_pressedView is not null)
        {
            _expandedLeaveDeadlineTimestamp = 0;
            return false;
        }

        if (Win32.GetCursorPos(out var cursor) == 0) return false;

        long now = Stopwatch.GetTimestamp();
        if (_frame.IsInsideTargetShell(_monitor, view, cursor))
        {
            _expandedLeaveDeadlineTimestamp = 0;
            return false;
        }

        if (_expandedLeaveDeadlineTimestamp == 0)
        {
            _expandedLeaveDeadlineTimestamp = now + ExpandedLeaveDebounceTicks;
            return false;
        }

        if (now < _expandedLeaveDeadlineTimestamp) return false;

        _expandedLeaveDeadlineTimestamp = 0;
        _kernel.CollapseExpandedMedia();
        return true;
    }

    private void TickFrame()
    {
        if (_disposed || !_settings.Enabled)
        {
            StopFrameTimer();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        float deltaSeconds = _frameTimerRunning
            ? Math.Clamp((float)((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency), 0f, 0.05f)
            : 0f;
        _lastFrameTimestamp = now;

        EvaluateExpandedLeave();

        var view = _kernel.ResolveActiveView();
        bool visible = view.Kind != IslandRenderKind.Hidden;
        bool ghostPass = visible && (_kernel.IsAltHeld && _settings.EnableAltClickThrough || view.IsGhostClickThrough);
        RenderNow(view, visible, ghostPass, deltaSeconds);

        if (!_frame.IsAnimating)
        {
            StopFrameTimer();
        }
    }

    private void RenderNow()
    {
        if (_disposed || !_settings.Enabled) return;
        var view = _kernel.ResolveActiveView();
        bool visible = view.Kind != IslandRenderKind.Hidden;
        bool ghostPass = visible && (_kernel.IsAltHeld && _settings.EnableAltClickThrough || view.IsGhostClickThrough);
        RenderNow(view, visible, ghostPass, 0f);
    }

    private void RenderNow(IslandActiveView view, bool visible, bool ghostPass, float deltaSeconds)
    {
        var shellBounds = _frame.RenderFrame(deltaSeconds, _monitor, view, visible);
        _surfaceHost.UpdateInteraction(shellBounds, visible, ghostPass, _frame.CornerRadius);
    }

    private void EnsureFrameTimer()
    {
        if (_frameTimerRunning) return;
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        int intervalMs = FrameIntervalMs();
        if (_frameTimer is null) Win32.SetTimer(_messageWindow.Handle, FrameFallbackTimerId, (uint)intervalMs, 0);
        else _frameTimer.Start(intervalMs);
        _frameTimerRunning = true;
    }

    private int FrameIntervalMs()
    {
        uint refreshHz = Math.Clamp(_monitor.RefreshHz, 30u, 360u);
        return Math.Max(1, (int)Math.Round(1000.0 / refreshHz));
    }

    private void StopFrameTimer()
    {
        if (!_frameTimerRunning) return;
        if (_frameTimer is null) Win32.KillTimer(_messageWindow.Handle, FrameFallbackTimerId);
        else _frameTimer.Stop();
        _frameTimerRunning = false;
    }

    private void StopTimers()
    {
        StopFrameTimer();
        StopPointerWatchdog();
        if (_countdownTimerRunning)
        {
            Win32.KillTimer(_messageWindow.Handle, CountdownTimerId);
            _countdownTimerRunning = false;
        }
    }

    private void UpdatePointerWatchdog(IslandActiveView view, bool visible, bool ghostPass)
    {
        bool needed = visible && !ghostPass && view.Kind == IslandRenderKind.MediaExpanded;
        if (!needed)
        {
            StopPointerWatchdog();
            return;
        }

        if (_pointerWatchdogRunning) return;
        Win32.SetTimer(_messageWindow.Handle, PointerWatchdogTimerId, PointerPollIntervalMs, 0);
        _pointerWatchdogRunning = true;
    }

    private void StopPointerWatchdog()
    {
        if (!_pointerWatchdogRunning) return;
        Win32.KillTimer(_messageWindow.Handle, PointerWatchdogTimerId);
        _pointerWatchdogRunning = false;
    }

    private static Win32.Point UnpackClientPoint(nint lp) =>
        new(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));

    private static IslandThemeTokens ResolveTokens(DynamicIslandSettings settings) =>
        IslandPalette.Resolve(
            settings.Material,
            settings.Accent,
            DesktopAppearance.IsSystemLight(),
            IslandWindowInterop.IsReducedTransparency(),
            IslandWindowInterop.IsHighContrast(),
            IslandWindowInterop.TryGetSystemAccentArgb());

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        StopTimers();
        if (_hotKeyRegistered)
        {
            IslandWindowInterop.UnregisterHotKey(_messageWindow.Handle, WakeHotKeyId);
            _hotKeyRegistered = false;
        }

        _frameTimer?.Dispose();
        _inputMonitor?.Dispose();
        _occlusionMonitor.Dispose();
        await _kernel.DisposeAsync();
        _frame.Dispose();
        _surfaceHost.Dispose();
        _messageWindow.Dispose();
    }
}
