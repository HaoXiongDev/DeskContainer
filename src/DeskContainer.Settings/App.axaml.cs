using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace DeskContainer.Settings;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.Args is [var configPath, var layoutPath, ..])
        {
            desktop.MainWindow = new SettingsWindow(Path.GetFullPath(configPath), Path.GetFullPath(layoutPath), Program.Owner);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
