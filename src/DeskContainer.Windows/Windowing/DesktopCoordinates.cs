using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed record DesktopMonitor(string Id, Win32.Rect WorkArea, uint Dpi, bool Primary)
{
    public Win32.Rect Bounds { get; init; } = WorkArea;
}

public static unsafe partial class DesktopCoordinates
{
    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Win32.Point point, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    // DEVMODEW from wingdi.h. No driver-specific data is requested.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint DisplayFrequency;
    }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW")]
    private static partial int EnumDisplaySettings(char* device, uint mode, ref DisplayMode settings);

    public static int GetFrameIntervalMs(nint window)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        var mode = new DisplayMode { Size = (ushort)sizeof(DisplayMode) };
        if (Win32.GetMonitorInfo(MonitorFromWindow(window, 2), ref info) == 0 ||
            EnumDisplaySettings(info.Device, uint.MaxValue, ref mode) == 0 || mode.DisplayFrequency < 24)
            return 16;
        return Math.Max(4, (int)Math.Round(1000d / mode.DisplayFrequency));
    }

    public static Win32.Rect? GetWorkArea(nint window, Win32.Point titleAnchor)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(MonitorFromWindow(window, 2), ref info) != 0 &&
            titleAnchor.X >= info.Bounds.Left && titleAnchor.X < info.Bounds.Right &&
            titleAnchor.Y >= info.Bounds.Top && titleAnchor.Y < info.Bounds.Bottom)
            return info.Work;
        return Win32.GetMonitorInfo(MonitorFromPoint(titleAnchor, 2), ref info) != 0 ? info.Work : null;
    }

    public static DesktopMonitor? GetMonitorAtCursor()
    {
        bool hasCursor = Win32.GetCursorPos(out var point) != 0;
        return ReadMonitor(MonitorFromPoint(point, hasCursor ? 2u : 1u));
    }

    public static DesktopMonitor? GetMonitorAtPoint(Win32.Point point) =>
        ReadMonitor(MonitorFromPoint(point, 2u));

    public static IReadOnlyList<DesktopMonitor> GetMonitors()
    {
        var monitors = new List<DesktopMonitor>();
        var handle = GCHandle.Alloc(monitors);
        try
        {
            if (Win32.EnumDisplayMonitors(0, 0, &Enumerate, GCHandle.ToIntPtr(handle)) == 0)
                throw new InvalidOperationException("无法枚举显示器。");
        }
        finally { handle.Free(); }
        if (monitors.Count == 0) throw new InvalidOperationException("当前没有可用显示器。");
        return monitors;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Enumerate(nint monitor, nint dc, Win32.Rect* rect, nint data)
    {
        if (ReadMonitor(monitor) is { } display)
            ((List<DesktopMonitor>)GCHandle.FromIntPtr(data).Target!).Add(display);
        return 1;
    }

    private static DesktopMonitor? ReadMonitor(nint monitor)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(monitor, ref info) == 0) return null;
        string device = new(info.Device);
        var display = new Win32.DisplayDevice { Size = (uint)sizeof(Win32.DisplayDevice) };
        string id = device;
        if (Win32.EnumDisplayDevices(device, 0, &display, 1) != 0 && display.Id[0] != '\0') id = new string(display.Id);
        if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) < 0) dpi = 96;
        return new(id, info.Work, dpi, (info.Flags & 1) != 0) { Bounds = info.Bounds };
    }

    internal static nint IconWindow(nint view)
    {
        nint icons = Win32.FindWindowEx(view, 0, "SysListView32", null);
        if (icons == 0) throw new InvalidOperationException("无法定位桌面图标坐标窗口。");
        return icons;
    }

    public static Win32.Point ScreenToView(nint view, Win32.Point point)
    {
        nint icons = IconWindow(view);
        nint previous = Win32.SetThreadDpiAwarenessContext(Win32.GetWindowDpiAwarenessContext(icons));
        try
        {
            if (Win32.PhysicalToLogicalPointForPerMonitorDPI(icons, ref point) == 0 || Win32.ScreenToClient(icons, ref point) == 0)
                throw new InvalidOperationException("无法将屏幕坐标转换到桌面视图。");
            return point;
        }
        finally { Win32.SetThreadDpiAwarenessContext(previous); }
    }

    public static Win32.Point ViewToScreen(nint view, Win32.Point point)
    {
        nint icons = IconWindow(view);
        nint previous = Win32.SetThreadDpiAwarenessContext(Win32.GetWindowDpiAwarenessContext(icons));
        try
        {
            if (Win32.ClientToScreen(icons, ref point) == 0 || Win32.LogicalToPhysicalPointForPerMonitorDPI(icons, ref point) == 0)
                throw new InvalidOperationException("无法将桌面视图坐标转换到屏幕。");
            return point;
        }
        finally { Win32.SetThreadDpiAwarenessContext(previous); }
    }
}
