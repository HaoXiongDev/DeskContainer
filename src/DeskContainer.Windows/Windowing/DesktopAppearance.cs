using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static partial class DesktopAppearance
{
    public const uint TransparencyPreviewMessage = 0x8006;
    private static bool _darkMenuInitialized;
    private static bool _darkMenuUnavailable;
    private static bool? _lastSystemMenuLight;

    private enum PreferredAppMode
    {
        Default = 0,
        AllowDark = 1,
        ForceDark = 2,
        ForceLight = 3,
    }

    public static bool ClientAnimationsEnabled =>
        SystemParametersInfo(0x1042, 0, out int enabled, 0) == 0 || enabled != 0;

    public static bool IsSystemLight() => OperatingSystem.IsWindows() &&
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is not 0;

    public static bool IsSystemTaskbarLight()
    {
        if (!OperatingSystem.IsWindows()) return false;
        object? value = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", null);
        return value is not null ? !Equals(value, 0) : IsSystemLight();
    }

    public static bool IsTransparencyEnabled() => !OperatingSystem.IsWindows() ||
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "EnableTransparency", 1) is not 0;

    public static bool IsImmersiveColorSetChange(nint lParam) =>
        lParam != 0 && string.Equals(Marshal.PtrToStringUni(lParam), "ImmersiveColorSet", StringComparison.Ordinal);

    public static void SyncSystemMenuTheme(bool force = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || _darkMenuUnavailable) return;
        bool light = IsSystemLight();
        if (_darkMenuInitialized && !force && _lastSystemMenuLight == light) return;
        try
        {
            SetPreferredAppMode(PreferredAppMode.AllowDark);
            if (_darkMenuInitialized || force) RefreshImmersiveColorPolicyState();
            FlushMenuThemes();
            _darkMenuInitialized = true;
            _lastSystemMenuLight = light;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            _darkMenuUnavailable = true;
        }
    }

    public static void AllowWindowDarkMode(nint window, bool allow)
    {
        if (window == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || _darkMenuUnavailable) return;
        try
        {
            _ = AllowDarkModeForWindow(window, allow);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            _darkMenuUnavailable = true;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int SystemParametersInfo(uint action, uint param, out int value, uint flags);
    [LibraryImport("uxtheme.dll", EntryPoint = "#104")]
    private static partial void RefreshImmersiveColorPolicyState();
    [LibraryImport("uxtheme.dll", EntryPoint = "#133")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool AllowDarkModeForWindow(nint window, [MarshalAs(UnmanagedType.U1)] bool allow);
    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial PreferredAppMode SetPreferredAppMode(PreferredAppMode mode);
    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
