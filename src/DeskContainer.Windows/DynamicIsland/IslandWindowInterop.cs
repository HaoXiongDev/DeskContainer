using System.Runtime.InteropServices;

namespace DeskContainer.Windows.DynamicIsland;

public enum UserNotificationState : uint
{
    NotPresent = 1,
    Busy = 2,
    RunningD3DFullScreen = 3,
    PresentationMode = 4,
    AcceptsNotifications = 5,
    QuietTime = 6,
    App = 7,
}

public sealed record MonitorGeometry(
    Win32.Rect Bounds,
    Win32.Rect WorkArea,
    uint Dpi,
    bool Primary,
    uint RefreshHz = 60);

public static unsafe partial class IslandWindowInterop
{
    public const int GwlExStyle = -20;
    public const int GwlStyle = -16;
    public const long WsExTransparent = 0x00000020L;
    public const long WsExToolWindow = 0x00000080L;
    public const long WsExTopMost = 0x00000008L;
    public const long WsExLayered = 0x00080000L;
    public const long WsExNoRedirectionBitmap = 0x00200000L;
    public const long WsExNoActivate = 0x08000000L;
    public const nint HwndTopMost = -1;
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModNoRepeat = 0x4000;
    public const uint VkSpace = 0x20;
    public const uint WmHotKey = 0x0312;
    public const uint WmMouseActivate = 0x0021;
    public const nint MaNoActivate = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DisplaySettings
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;
        public fixed char FormName[32];
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint IcmMethod;
        public uint IcmIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }

    [LibraryImport("shell32.dll")]
    public static partial int SHQueryUserNotificationState(out UserNotificationState state);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, out Win32.Rect value, uint size);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", SetLastError = true)]
    private static partial int GetClassNameNative(nint hwnd, char* buffer, int maxCount);

    [LibraryImport("user32.dll")]
    public static partial int IsIconic(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial int SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Win32.Point point, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int SystemParametersInfoHighContrast(uint action, uint param, ref HighContrastInfo info, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int EnumDisplaySettings(string? deviceName, int modeNumber, ref DisplaySettings settings);

    public static string GetWindowClassName(nint hwnd)
    {
        if (hwnd == 0)
        {
            return "";
        }

        Span<char> buffer = stackalloc char[128];
        fixed (char* ptr = buffer)
        {
            int length = GetClassNameNative(hwnd, ptr, buffer.Length);
            return length > 0 ? new string(ptr, 0, length) : "";
        }
    }

    public static bool TryGetExtendedFrameBounds(nint hwnd, out Win32.Rect bounds)
    {
        bounds = default;
        const uint dwmwaExtendedFrameBounds = 9;
        if (hwnd != 0 && DwmGetWindowAttribute(hwnd, dwmwaExtendedFrameBounds, out bounds, (uint)sizeof(Win32.Rect)) == 0 &&
            bounds.Width > 0 && bounds.Height > 0)
        {
            return true;
        }

        return hwnd != 0 && Win32.GetWindowRect(hwnd, out bounds) != 0 && bounds.Width > 0 && bounds.Height > 0;
    }

    public static bool SetWindowClickThrough(nint hwnd, bool clickThrough)
    {
        if (hwnd == 0 || Win32.IsWindow(hwnd) == 0)
        {
            return false;
        }

        long current = Win32.GetWindowLongPtr(hwnd, GwlExStyle);
        long updated = clickThrough ? (current | WsExTransparent) : (current & ~WsExTransparent);
        if (updated == current)
        {
            return true;
        }

        SetWindowLongPtr(hwnd, GwlExStyle, (nint)updated);
        const uint flags = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020; // NOMOVE|NOSIZE|NOZORDER|NOACTIVATE|FRAMECHANGED
        return Win32.SetWindowPos(hwnd, 0, 0, 0, 0, 0, flags) != 0;
    }

    public static MonitorGeometry GetPrimaryMonitor()
    {
        nint monitor = MonitorFromPoint(new Win32.Point(0, 0), 1); // MONITOR_DEFAULTTOPRIMARY
        return ReadMonitorGeometry(monitor)
            ?? new MonitorGeometry(new Win32.Rect(0, 0, 1920, 1080), new Win32.Rect(0, 0, 1920, 1040), 96, true, 60);
    }

    public static MonitorGeometry? GetMonitorForWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return null;
        }

        nint monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        return ReadMonitorGeometry(monitor);
    }

    private static MonitorGeometry? ReadMonitorGeometry(nint monitor)
    {
        if (monitor == 0)
        {
            return null;
        }

        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (Win32.GetMonitorInfo(monitor, ref info) == 0)
        {
            return null;
        }

        if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) < 0 || dpi == 0)
        {
            dpi = 96;
        }

        var settings = new DisplaySettings { Size = (ushort)sizeof(DisplaySettings) };
        string deviceName = new(info.Device);
        uint refreshHz = 60;
        if (EnumDisplaySettings(deviceName, -1, ref settings) != 0 ||
            EnumDisplaySettings(null, -1, ref settings) != 0)
        {
            if (settings.DisplayFrequency is >= 24 and <= 1000)
            {
                refreshHz = settings.DisplayFrequency;
            }
        }

        return new MonitorGeometry(info.Bounds, info.Work, dpi, (info.Flags & 1) != 0, refreshHz);
    }

    public static bool IsReducedTransparency()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "EnableTransparency",
            1) is 0;
    }

    public static bool IsHighContrast()
    {
        var info = new HighContrastInfo { Size = (uint)sizeof(HighContrastInfo) };
        return SystemParametersInfoHighContrast(0x0042, info.Size, ref info, 0) != 0 && (info.Flags & 1) != 0;
    }

    public static uint? TryGetSystemAccentArgb()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM",
            "AccentColor",
            null) is int raw)
        {
            uint abgr = unchecked((uint)raw);
            uint r = abgr & 0xFF;
            uint g = (abgr >> 8) & 0xFF;
            uint b = (abgr >> 16) & 0xFF;
            return 0xFF000000u | (r << 16) | (g << 8) | b;
        }

        return null;
    }

    public static bool IsDesktopOrShellWindow(nint hwnd)
    {
        if (hwnd == 0 || hwnd == Win32.GetShellWindow())
        {
            return true;
        }

        string className = GetWindowClassName(hwnd);
        return className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";
    }
}
