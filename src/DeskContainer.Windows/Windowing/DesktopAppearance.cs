namespace DeskContainer.Windows;

public static class DesktopAppearance
{
    public const uint TransparencyPreviewMessage = 0x8006;

    public static bool IsSystemLight() => OperatingSystem.IsWindows() &&
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is not 0;
}
