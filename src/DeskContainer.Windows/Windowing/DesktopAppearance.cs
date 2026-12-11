using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static partial class DesktopAppearance
{
    public const uint TransparencyPreviewMessage = 0x8006;

    public static bool ClientAnimationsEnabled =>
        SystemParametersInfo(0x1042, 0, out int enabled, 0) == 0 || enabled != 0;

    public static bool IsSystemLight() => OperatingSystem.IsWindows() &&
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is not 0;

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int SystemParametersInfo(uint action, uint param, out int value, uint flags);
}
