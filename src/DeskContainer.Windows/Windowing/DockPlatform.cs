using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class DockPlatform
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

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint Size, Flags;
        public nint Scheme;
    }

    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static bool TryGetTaskbar(out Win32.Rect bounds, out Win32.Rect monitor, out Win32.Rect workArea, out uint edge)
    {
        var bar = new AppBarData { Size = (uint)sizeof(AppBarData) };
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        bool found = SHAppBarMessage(5, ref bar) != 0; // ABM_GETTASKBARPOS
        var point = new Win32.Point(bar.Bounds.Left + bar.Bounds.Width / 2, bar.Bounds.Top + bar.Bounds.Height / 2);
        nint screen = Win32.MonitorFromPoint(point, 1);
        bool hasMonitor = Win32.GetMonitorInfo(screen, ref info) != 0;
        bounds = bar.Bounds;
        edge = found ? bar.Edge : 3;
        monitor = info.Bounds;
        workArea = info.Work;
        return hasMonitor;
    }

    public static bool AnimationsEnabled => ReadSystemParameter(0x1042, 0, out int value, 0) == 0 || value != 0;

    public static uint SystemColor(int index)
    {
        uint color = GetSysColor(index);
        return 0xff000000 | (color & 0xff) << 16 | color & 0xff00 | color >> 16;
    }

    public static void TrackPointerExit(nint window)
    {
        var tracking = new MouseTracking { Size = (uint)sizeof(MouseTracking), Flags = 2, Window = window };
        TrackMouseEvent(ref tracking);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        public uint Size, Flags;
        public nint Window;
        public uint HoverTime;
    }

    public static bool HighContrastEnabled
    {
        get
        {
            var value = new HighContrast { Size = (uint)sizeof(HighContrast) };
            return ReadHighContrast(0x0042, value.Size, ref value, 0) != 0 && (value.Flags & 1) != 0;
        }
    }

    public static DesktopItemVisual LoadIcon(string path, string name)
    {
        const uint loadFromFile = 0x0010;
        nint icon = LoadImage(0, path, 1, 256, 256, loadFromFile);
        if (icon == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), path);
        return new DesktopItemVisual(name, icon);
    }

    public static void OpenSettingsUri()
    {
        nint result = ShellExecute(0, "open", "ms-settings:", null, null, 1);
        if (result.ToInt64() <= 32) throw new InvalidOperationException("无法打开 Windows 设置。");
    }

    [LibraryImport("shell32.dll")] private static partial nuint SHAppBarMessage(uint message, ref AppBarData data);
    [LibraryImport("user32.dll")] private static partial uint GetSysColor(int index);
    [LibraryImport("user32.dll")] private static partial int TrackMouseEvent(ref MouseTracking tracking);
    [LibraryImport("user32.dll", EntryPoint = "LoadImageW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint LoadImage(nint instance, string path, uint type, int width, int height, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int ReadSystemParameter(uint action, uint parameter, out int result, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int ReadHighContrast(uint action, uint parameter, ref HighContrast result, uint flags);
    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint ShellExecute(nint window, string verb, string file, string? parameters, string? directory, int show);
}
