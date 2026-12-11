using Avalonia;
using Avalonia.Themes.Fluent;

namespace DeskContainer.Windows;

public static class DesktopRendering
{
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized || Application.Current is not null) return;

        AppBuilder.Configure<DesktopApplication>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
                CompositionMode = [Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface],
            })
            .SetupWithoutStarting();
        _initialized = true;
    }

    private sealed class DesktopApplication : Application
    {
        public DesktopApplication() => Styles.Add(new FluentTheme());
    }
}
