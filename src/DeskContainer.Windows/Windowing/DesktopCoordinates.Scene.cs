using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class DesktopCoordinates
{
    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    [LibraryImport("user32.dll")]
    private static partial int IsZoomed(nint window);

    public static (Win32.Rect Bounds, bool Maximized, bool Hidden)? ForegroundScene()
    {
        nint window = Win32.GetForegroundWindow();
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(MonitorFromWindow(window, 1), ref info) == 0) return null;
        bool hidden = SHQueryUserNotificationState(out int state) >= 0 && state is 1 or 3 or 4;
        var screen = info.Bounds;
        if (window == 0 || window == Win32.GetShellWindow() || Win32.HasClass(window, "WorkerW") ||
            Win32.HasClass(window, "Progman") || Win32.GetWindowRect(window, out var rect) == 0)
            return (screen, false, hidden);

        bool maximized = IsZoomed(window) != 0 && rect.Top <= info.Work.Top + 2;
        bool covers = rect.Left <= screen.Left && rect.Top <= screen.Top &&
            rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
        const int caption = 0x00C00000;
        bool borderless = (Win32.GetWindowLong(window, -16) & caption) == 0;
        return (screen, maximized, hidden || (covers && (borderless || !maximized)));
    }
}
