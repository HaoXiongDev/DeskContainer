using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public static unsafe partial class DesktopCoordinates
{
    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    [LibraryImport("user32.dll")]
    private static partial int IsZoomed(nint window);

    public static (Win32.Rect Bounds, bool Maximized, bool Hidden)? ForegroundScene() =>
        ForegroundScene(fileDrag: false);

    public static (Win32.Rect Bounds, bool Maximized, bool Hidden)? ForegroundScene(bool fileDrag)
    {
        nint window = Win32.GetForegroundWindow();
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(MonitorFromWindow(window, 1), ref info) == 0) return null;
        bool hidden = SHQueryUserNotificationState(out int state) >= 0 && SuppressOverlay(state, fileDrag);
        var screen = info.Bounds;
        if (hidden) return (screen, false, true);
        // A transient focus gap or popup should not bring the island back over a full-screen app.
        if (window == 0 || Win32.HasClass(window, "#32768") || Win32.HasClass(window, "SysDragImage"))
            return null;
        if (window == Win32.GetShellWindow() || Win32.HasClass(window, "WorkerW") || Win32.HasClass(window, "Progman") ||
            (NativeMethods.GetWindowThreadProcessId(window, out uint owner) != 0 && owner == Environment.ProcessId))
            return (screen, false, false);

        bool maximized = IsZoomed(window) != 0;
        if (fileDrag) return (screen, maximized, false);
        // The invisible resize border can extend outside the work area even when maximized.
        if (Win32.GetClientRect(window, out var client) == 0) return null;
        if (client.Width < screen.Width || client.Height < screen.Height)
            return (screen, maximized, false);
        var origin = new Win32.Point();
        if (Win32.ClientToScreen(window, ref origin) == 0) return null;
        var content = new Win32.Rect(origin.X, origin.Y, client.Width, client.Height);
        return (screen, maximized, IsFullScreen(screen, info.Work, content, maximized));
    }

    // Keep respecting unavailable desktops and presentation mode while showing a drop target.
    internal static bool SuppressOverlay(int notificationState, bool fileDrag) =>
        notificationState is 1 or 4 || (notificationState == 3 && !fileDrag);

    internal static bool IsFullScreen(Win32.Rect screen, Win32.Rect work, Win32.Rect content, bool maximized)
    {
        if (content.Left > screen.Left || content.Top > screen.Top ||
            content.Right < screen.Right || content.Bottom < screen.Bottom) return false;

        // With an auto-hidden taskbar or no taskbar, a maximized app can fill the monitor.
        return !maximized || screen.Width - work.Width > 2 || screen.Height - work.Height > 2;
    }
}
