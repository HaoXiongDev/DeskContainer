using DeskContainer.Core;
using Microsoft.UI.Xaml;

namespace DeskContainer.Settings;

public sealed partial class App : Application
{
    private SettingsWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        string path = Path.GetFullPath(arguments.Length > 1
            ? arguments[1]
            : Path.Combine(AppContext.BaseDirectory, "..", AppSettingsStore.FileName));
        string layoutPath = arguments.Length > 2 ? Path.GetFullPath(arguments[2]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer", "layout.json");
        nint owner = arguments.Length > 3 && nint.TryParse(arguments[3], System.Globalization.CultureInfo.InvariantCulture,
            out nint window) ? window : 0;
        _window = new SettingsWindow(path, layoutPath, owner);
        _window.Activate();
    }

}
