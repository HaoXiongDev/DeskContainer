using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed record DockEntry(nint Window, uint Pid, string Title, DesktopItemVisual? Icon, string Symbol = "");

internal sealed class TaskbarHost(Action menu, nint menuOwner, nint receiver, Func<bool> isMenuOpen) : IDisposable
{
    internal const uint WinKeyMessage = 0x8027;
    internal const uint DodgeTimerId = 20;

    private sealed class ScreenHost(DesktopMonitor monitor, DockIsland start, DockIsland apps, DockIsland status, DockDwellGlow dwell)
    {
        internal DesktopMonitor Monitor { get; } = monitor;
        internal DockIsland Start { get; } = start;
        internal DockIsland Apps { get; } = apps;
        internal DockIsland Status { get; } = status;
        internal DockDwellGlow Dwell { get; } = dwell;
        internal DockDodge Dodge { get; } = new();
        internal DockWindowState WindowState { get; set; }
        internal bool Expanded { get; private set; }
        internal bool IsSliding => Start.IsSliding || Apps.IsSliding || Status.IsSliding;

        internal void SetExpanded(bool expanded)
        {
            Expanded = expanded;
            Start.SetExpanded(expanded);
            Apps.SetExpanded(expanded);
            Status.SetExpanded(expanded);
        }
    }

    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly List<ScreenHost> _screens = [];
    private readonly List<DockIsland> _windows = [];
    private readonly List<DockEntry> _entries = [];
    // Reuse the Shell image lists across windows. The loader rejects padded
    // jumbo images whose actual artwork is only a thumbnail in one corner.
    private readonly DesktopShellItem.DesktopIconLoader _icons = new(256, showShortcutArrow: false);
    private readonly bool _animations = DesktopAppearance.ClientAnimationsEnabled;
    private TaskbarSignals? _signals;
    private WinKeySubscription? _winKey;
    private Process? _guard;
    private nint _active;
    private int _minute = -1;
    private bool _light;
    private bool _shown;
    private bool _popupOpen;
    private uint _dodgeTimerInterval;
    private long _nextWindowStateCheck;
    private long _lastDodgeFrame;
    private Exception? _failure;
    private bool _disposed;
    private long _nextRefresh;

    internal void Start()
    {
        _signals = new(TaskbarGuard.Prefix + _id);
        DockIsland Create(string name, uint dpi, Action<int> command)
        {
            var view = new DockIsland(name, dpi, command, menu, error =>
            {
                _failure = error;
                _signals?.Stop.Set();
            });
            _windows.Add(view);
            return view;
        }
        foreach (var monitor in DesktopCoordinates.GetMonitors())
        {
            var start = Create("开始", monitor.Dpi, i => TaskbarShell.Shortcut(i == 0 ? (byte)0 : (byte)'S'));
            var apps = Create("应用", monitor.Dpi, i => Activate(i, Layout(monitor).Capacity));
            var status = Create("状态", monitor.Dpi, i =>
            {
                if (i == 0) menu();
                else TaskbarShell.Shortcut(i == 1 ? (byte)'A' : (byte)'N');
            });
            var dwell = new DockDwellGlow(monitor.Bounds.ToLayout(), monitor.Dpi, error =>
            {
                _failure = error;
                _signals?.Stop.Set();
            });
            _screens.Add(new(monitor, start, apps, status, dwell));
        }
        Refresh();
        if (_failure is not null) throw _failure;
        using var owner = Process.GetCurrentProcess();
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(info.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        info.ArgumentList.Add(TaskbarGuard.Argument);
        info.ArgumentList.Add(owner.Id.ToString());
        info.ArgumentList.Add(owner.StartTime.ToUniversalTime().Ticks.ToString());
        info.ArgumentList.Add(_id);
        info.ArgumentList.Add(receiver.ToString());
        _guard = Process.Start(info) ?? throw new InvalidOperationException("无法启动任务栏恢复进程。");
        _winKey = new(receiver, WinKeyMessage);
        _signals.Pulse.Set();
    }

    internal bool Tick()
    {
        if (_failure is not null) throw _failure;
        if (_guard is null || _signals is null) return false;
        if (_guard.HasExited)
        {
            if (_guard.ExitCode != 0) throw new InvalidOperationException("自绘任务栏已停止，请检查恢复热键及日志。");
            return false;
        }
        if (_signals.Stop.WaitOne(0)) return false;
        _signals.Pulse.Set();
        if (!_signals.Active.WaitOne(0)) return true;
        if (!_shown)
        {
            _shown = true;
            _lastDodgeFrame = Environment.TickCount64;
            Refresh();
            EvaluateDodge(forceWindowCheck: true);
            return true;
        }
        if (_screens.Any(s => s.Expanded) &&
            (Environment.TickCount64 >= _nextRefresh || _active != Win32.GetForegroundWindow()))
        {
            Refresh();
        }
        EvaluateDodge(forceWindowCheck: false);
        return true;
    }

    internal void TickDodge()
    {
        if (!_shown || _disposed || _signals is null || !_signals.Active.WaitOne(0)) return;
        EvaluateDodge(forceWindowCheck: false);
    }

    internal void OnWinKey()
    {
        if (!_shown || _disposed || _screens.Count == 0) return;
        ScreenHost target = _screens[0];
        if (Win32.GetCursorPos(out var cursor) != 0)
        {
            var found = _screens.FirstOrDefault(s => Contains(s.Monitor.Bounds, cursor));
            if (found is not null) target = found;
        }
        target.Dodge.Summon();
        target.Dwell.Hide();
        if (!target.Expanded)
        {
            Refresh();
            target.SetExpanded(true);
        }
        SetDodgeTimer(16);
    }

    private void EvaluateDodge(bool forceWindowCheck)
    {
        long now = Environment.TickCount64;
        double delta = _lastDodgeFrame == 0 ? 0.016d : Math.Clamp((now - _lastDodgeFrame) / 1000d, 0.001d, 0.05d);
        _lastDodgeFrame = now;

        if (forceWindowCheck || now >= _nextWindowStateCheck)
        {
            _nextWindowStateCheck = now + 200;
            foreach (var screen in _screens)
            {
                screen.WindowState = TaskbarShell.GetMonitorWindowState(screen.Monitor.Bounds) switch
                {
                    MonitorWindowState.Maximized => DockWindowState.Maximized,
                    MonitorWindowState.Fullscreen => DockWindowState.Fullscreen,
                    _ => DockWindowState.Normal,
                };
            }
        }

        bool hasCursor = Win32.GetCursorPos(out var cursor) != 0;
        bool flyoutOpen = TaskbarShell.IsShellFlyoutForeground(out var flyoutMonitor);
        bool anyMenuOpen = _popupOpen || isMenuOpen();
        bool needFastFrames = false;
        bool anyManaged = false;

        foreach (var screen in _screens)
        {
            var bounds = screen.Monitor.Bounds;
            bool pointerOnMonitor = hasCursor && Contains(bounds, cursor);
            double distBottomDip = pointerOnMonitor ? (bounds.Bottom - cursor.Y) * 96d / screen.Monitor.Dpi : double.MaxValue;
            bool flyoutHere = flyoutOpen && (flyoutMonitor is { } fm
                ? fm.Equals(bounds)
                : pointerOnMonitor || _screens.Count == 1);
            bool holdOpen = anyMenuOpen || flyoutHere;

            var frame = screen.Dodge.Update(now, screen.WindowState, pointerOnMonitor, distBottomDip, holdOpen);
            if (frame.TargetVisible != screen.Expanded)
            {
                if (frame.TargetVisible) Refresh();
                screen.SetExpanded(frame.TargetVisible);
            }

            bool glowAnimating = screen.Dwell.Update(frame.IsDwelling, frame.DwellProgress, delta, _animations);
            if (screen.WindowState != DockWindowState.Normal) anyManaged = true;
            if (frame.NeedsFrames || glowAnimating || screen.IsSliding ||
                (screen.WindowState != DockWindowState.Normal && pointerOnMonitor && distBottomDip <= 24d))
            {
                needFastFrames = true;
            }
        }

        SetDodgeTimer(needFastFrames ? 16u : anyManaged ? 60u : 0u);
    }

    private void SetDodgeTimer(uint intervalMs)
    {
        if (_dodgeTimerInterval == intervalMs || _disposed) return;
        _dodgeTimerInterval = intervalMs;
        if (intervalMs == 0) Win32.KillTimer(receiver, DodgeTimerId);
        else Win32.SetTimer(receiver, DodgeTimerId, intervalMs, 0);
    }

    private static bool Contains(Win32.Rect bounds, Win32.Point point) =>
        point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom;

    private DockLayout Layout(DesktopMonitor monitor) => DockLayout.Create(monitor.Bounds.ToLayout(), monitor.Dpi, _entries.Count);

    private void Refresh()
    {
        _nextRefresh = Environment.TickCount64 + 1000;
        var apps = TaskbarShell.Applications();
        nint active = Win32.GetForegroundWindow();
        bool light = DesktopAppearance.IsSystemTaskbarLight();
        bool repaint = _minute == -1 || _light != light;
        bool changed = repaint || active != _active;
        if (_entries.Count == 0)
        {
            _entries.Add(new(0, 0, "文件资源管理器", ShellIcon(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")), "\uE8B7"));
            _entries.Add(new(0, 0, "回收站", ShellIcon("::{645FF040-5081-101B-9F08-00AA002F954E}"), "\uE74D"));
        }
        for (int i = _entries.Count - 2; i > 0; i--)
        {
            var previous = _entries[i];
            int index = apps.FindIndex(x => x.Handle == previous.Window && x.ProcessId == previous.Pid);
            if (index < 0)
            {
                _entries.RemoveAt(i);
                previous.Icon?.Dispose();
                changed = true;
            }
            else
            {
                if (previous.Title != apps[index].Title)
                {
                    _entries[i] = previous with { Title = apps[index].Title };
                    changed = true;
                }
                apps.RemoveAt(index);
            }
        }
        foreach (var app in apps)
        {
            _entries.Insert(_entries.Count - 1, new(app.Handle, app.ProcessId, app.Title,
                ApplicationIcon(app.Handle, app.ProcessId, app.Title)));
            changed = true;
        }
        var now = DateTime.Now;
        foreach (var screen in _screens)
        {
            var layout = Layout(screen.Monitor);
            if (repaint) screen.Start.Start(layout.Start, light);
            if (changed) screen.Apps.Apps(layout, _entries, active, light);
            if (repaint || now.Minute != _minute) screen.Status.Status(layout.Status, light, now);
        }
        _minute = now.Minute;
        _light = light;
        _active = active;
    }

    private DesktopItemVisual ApplicationIcon(nint hwnd, uint pid, string title)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            // File Explorer folders and hosted apps own individual window icons.
            if (process.ProcessName is not ("explorer" or "ApplicationFrameHost" or "dllhost" or "rundll32") &&
                process.MainModule?.FileName is { } path && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
                ShellIcon(path) is { } image)
                return image;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
        {
            // An elevated process may deny access to the executable.
        }
        return TaskbarShell.WindowIcon(hwnd, title);
    }

    private DesktopItemVisual? ShellIcon(string path)
    {
        try { return _icons.Load(path); }
        catch (Exception error)
        {
            AppLog.Write("WARN", "任务栏将使用备用图标。", error);
            return null;
        }
    }

    private void Activate(int index, int capacity)
    {
        if (index == capacity - 1 && _entries.Count > capacity)
        {
            var items = _entries.ToArray();
            nint popup = Win32.CreatePopupMenu();
            if (popup == 0) return;
            _popupOpen = true;
            try
            {
                for (int i = 0; i < items.Length; i++)
                    Win32.AppendMenu(popup, 0, (nuint)i + 1, items[i].Title.Replace("&", "&&"));
                Win32.GetCursorPos(out var point);
                Win32.SetForegroundWindow(menuOwner);
                uint result = Win32.TrackPopupMenu(popup, 0x102, point.X, point.Y, 0, menuOwner, 0);
                if (result != 0) Launch(items[result - 1]);
            }
            finally
            {
                _popupOpen = false;
                Win32.DestroyMenu(popup);
            }
        }
        else if (index >= 0 && index < _entries.Count) Launch(_entries[index]);
    }

    private static void Launch(DockEntry entry)
    {
        if (entry.Window == 0)
        {
            using var opened = Process.Start(new ProcessStartInfo("explorer.exe",
                entry.Symbol == "\uE74D" ? "shell:RecycleBinFolder" : "") { UseShellExecute = true });
        }
        else if (TaskbarShell.Owner(entry.Window) == entry.Pid) TaskbarShell.SwitchTo(entry.Window);
    }

    internal void Stop() => _signals?.Stop.Set();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Win32.KillTimer(receiver, DodgeTimerId);
        _dodgeTimerInterval = 0;
        _winKey?.Dispose();
        _winKey = null;
        Stop();
        foreach (var screen in _screens) screen.Dwell.Dispose();
        foreach (var view in _windows) view.Dispose();
        foreach (var entry in _entries) entry.Icon?.Dispose();
        _icons.Dispose();
        _signals?.Dispose();
        _signals = null;
        if (_guard is { } guard)
        {
            _ = Task.Run(() =>
            {
                using (guard)
                {
                    try
                    {
                        guard.WaitForExit();
                        TaskbarJournal.RecoverPending();
                    }
                    catch (Exception error) { AppLog.Write("ERROR", "任务栏恢复重试失败。", error); }
                }
            });
        }
    }
}
