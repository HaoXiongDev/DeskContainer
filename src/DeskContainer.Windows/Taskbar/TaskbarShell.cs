using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public enum MonitorWindowState
{
    Normal,
    Maximized,
    Fullscreen,
}

public static partial class TaskbarShell
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint Callback, Edge;
        public Win32.Rect Bounds;
        public nint Parameter;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHAppBarMessage")]
    private static partial nuint AppBar(uint message, ref AppBarData data);

    [LibraryImport("user32.dll")]
    private static partial int RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    private static partial int ShowWindowAsync(nint window, int command);

    [LibraryImport("user32.dll")]
    private static partial int IsIconic(nint window);

    [LibraryImport("user32.dll")]
    private static partial int IsZoomed(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint CopyIcon(nint icon);

    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static partial nint GetClassLongPtr(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static unsafe partial int GetWindowText(nint window, char* text, int capacity);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint window, uint message, nuint wp, nint lp,
        uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "keybd_event")]
    private static partial void KeyEvent(byte key, byte scan, uint flags, nuint extra);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetSystemPowerStatus(out SystemPowerStatus status);

    public static bool TryGetBatteryStatus(out int percent, out bool charging)
    {
        if (GetSystemPowerStatus(out var status) != 0 &&
            (status.BatteryFlag & 128) == 0 && // not "no system battery"
            status.BatteryLifePercent <= 100)
        {
            percent = status.BatteryLifePercent;
            charging = (status.BatteryFlag & 8) != 0 || status.AcLineStatus == 1;
            return true;
        }
        percent = 100;
        charging = false;
        return false;
    }

    private static AppBarData Data(nint hwnd = 0) => new() { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = hwnd };

    public static bool AutoHide
    {
        get
        {
            var data = Data();
            return (AppBar(4, ref data) & 1) != 0;
        }
        set
        {
            var data = Data();
            data.Parameter = value ? 1 : 0;
            AppBar(10, ref data);
        }
    }

    public static bool RegisterRestoreKey(nint window) => RegisterHotKey(window, 1, 0x4006, 0x7A) != 0; // Ctrl+Shift+F11

    public static uint Owner(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    public static IEnumerable<nint> Taskbars()
    {
        uint explorer = Owner(Win32.GetShellWindow());
        if (explorer == 0) yield break;
        foreach (string name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint window = 0;
            while ((window = Win32.FindWindowEx(0, window, name, null)) != 0)
                if (Owner(window) == explorer) yield return window;
        }
    }

    public static bool IsTaskbar(nint window) => Win32.HasClass(window, "Shell_TrayWnd") ||
        Win32.HasClass(window, "Shell_SecondaryTrayWnd");

    public static void SetVisible(nint window, bool visible) => ShowWindowAsync(window, visible ? 4 : 0);

    public static void Shortcut(byte key)
    {
        KeyEvent(0x5B, 0, 0, 0);
        if (key != 0)
        {
            KeyEvent(key, 0, 0, 0);
            KeyEvent(key, 0, 2, 0);
        }
        KeyEvent(0x5B, 0, 2, 0);
    }

    public static void SwitchTo(nint hwnd)
    {
        if (hwnd == Win32.GetForegroundWindow()) ShowWindowAsync(hwnd, 6);
        else
        {
            if (IsIconic(hwnd) != 0) ShowWindowAsync(hwnd, 9);
            Win32.SetForegroundWindow(hwnd);
        }
    }

    private static nint _cachedForeground;
    private static bool _cachedIsShellFlyout;

    public static bool IsShellFlyoutForeground(out Win32.Rect? flyoutMonitorBounds)
    {
        nint foreground = Win32.GetForegroundWindow();
        if (foreground != _cachedForeground)
        {
            _cachedForeground = foreground;
            _cachedIsShellFlyout = CheckShellFlyout(foreground);
        }
        if (!_cachedIsShellFlyout || foreground == 0)
        {
            flyoutMonitorBounds = null;
            return false;
        }
        if (Win32.GetWindowRect(foreground, out var rect) != 0 &&
            DesktopCoordinates.GetMonitorAtPoint(new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)) is { } monitor)
        {
            flyoutMonitorBounds = monitor.Bounds;
            return true;
        }
        flyoutMonitorBounds = null;
        return true;
    }

    private static bool CheckShellFlyout(nint hwnd)
    {
        if (hwnd == 0) return false;
        uint pid = Owner(hwnd);
        if (pid == 0 || pid == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public static MonitorWindowState GetMonitorWindowState(Win32.Rect screen)
    {
        nint shell = Win32.GetShellWindow();
        nint foreground = Win32.GetForegroundWindow();
        if (foreground == _cachedForeground && _cachedIsShellFlyout)
            foreground = 0;

        bool hasMaximized = false;
        nint hwnd = 0;
        for (int i = 0; i < 4096 && (hwnd = Win32.FindWindowEx(0, hwnd, null, null)) != 0; i++)
        {
            if (hwnd == shell || Win32.IsWindowVisible(hwnd) == 0 || IsIconic(hwnd) != 0) continue;
            if (IsTaskbar(hwnd) || Win32.HasClass(hwnd, "WorkerW") || Win32.HasClass(hwnd, "Progman")) continue;
            uint pid = Owner(hwnd);
            if (pid == 0 || pid == Environment.ProcessId) continue;
            int ex = Win32.GetWindowLong(hwnd, -20);
            if ((ex & 0x00000080) != 0) continue; // WS_EX_TOOLWINDOW
            if ((ex & 0x00080020) == 0x00080020) continue; // WS_EX_LAYERED | WS_EX_TRANSPARENT overlay
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (Win32.GetWindowRect(hwnd, out var rect) == 0) continue;

            // Check whether this window actually occupies this monitor (avoid neighbor border bleed).
            int cx = rect.Left + rect.Width / 2;
            int cy = rect.Top + rect.Height / 2;
            bool centerOnScreen = cx >= screen.Left && cx < screen.Right && cy >= screen.Top && cy < screen.Bottom;
            bool overlapsBottom = rect.Right > screen.Left && rect.Left < screen.Right &&
                rect.Bottom >= screen.Bottom - 2 && rect.Top < screen.Bottom;
            if (!centerOnScreen && !overlapsBottom) continue;

            // Check IsZoomed before Covers so DWM-padded maximized windows classify as Maximized (220ms),
            // while non-maximized windows covering the whole monitor classify as Fullscreen (360ms).
            if (IsZoomed(hwnd) != 0 && centerOnScreen)
            {
                if (hwnd == _cachedForeground && _cachedIsShellFlyout) continue;
                hasMaximized = true;
                continue;
            }

            if (hwnd == foreground && rect.Left <= screen.Left && rect.Right >= screen.Right &&
                rect.Top <= screen.Top && rect.Bottom >= screen.Bottom)
            {
                return MonitorWindowState.Fullscreen;
            }
        }
        return hasMaximized ? MonitorWindowState.Maximized : MonitorWindowState.Normal;
    }

    public static bool IsFullscreen(Win32.Rect screen) => Covers(Win32.GetForegroundWindow(), screen);

    public static bool HasFullscreenOverlay(Win32.Rect screen, Win32.Point point) =>
        IsFullscreen(screen) || Covers(Win32.GetAncestor(Win32.WindowFromPoint(point), 2), screen);

    private static bool Covers(nint hwnd, Win32.Rect screen)
    {
        return hwnd != 0 && hwnd != Win32.GetShellWindow() && !IsTaskbar(hwnd) &&
            !Win32.HasClass(hwnd, "WorkerW") && !Win32.HasClass(hwnd, "Progman") &&
            Win32.GetWindowRect(hwnd, out var rect) != 0 && rect.Left <= screen.Left &&
            rect.Right >= screen.Right && rect.Top <= screen.Top && rect.Bottom >= screen.Bottom;
    }

    public static unsafe List<(nint Handle, uint ProcessId, string Title)> Applications()
    {
        var entries = new List<(nint, uint, string)>();
        char* title = stackalloc char[512];
        nint shell = Win32.GetShellWindow();
        nint hwnd = 0;
        for (int i = 0; i < 4096 && (hwnd = Win32.FindWindowEx(0, hwnd, null, null)) != 0; i++)
        {
            if (hwnd == shell || Win32.IsWindowVisible(hwnd) == 0) continue;
            int ex = Win32.GetWindowLong(hwnd, -20);
            if ((ex & 0x08000080) != 0 || ((ex & 0x40000) == 0 && Win32.GetWindow(hwnd, 4) != 0)) continue;
            uint pid = Owner(hwnd);
            if (pid == Environment.ProcessId || pid == 0 || IsTaskbar(hwnd)) continue;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            int length = GetWindowText(hwnd, title, 512);
            if (length > 0) entries.Add((hwnd, pid, new string(title, 0, length)));
        }
        return entries;
    }

    public static DesktopItemVisual WindowIcon(nint hwnd, string title)
    {
        if (SendMessageTimeout(hwnd, 0x7F, 1, (nint)Win32.GetDpiForWindow(hwnd), 0x22, 60, out nint icon) == 0 || icon == 0)
            icon = GetClassLongPtr(hwnd, -14);
        if (icon == 0) icon = Win32.LoadIcon(0, 32512);
        return new(title, CopyIcon(icon));
    }
}
