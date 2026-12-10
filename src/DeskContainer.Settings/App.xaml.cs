using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
        if (arguments.Length < 5 || !nint.TryParse(arguments[3], CultureInfo.InvariantCulture, out nint owner) ||
            !int.TryParse(arguments[4], CultureInfo.InvariantCulture, out int ownerId))
        {
            Exit();
            return;
        }

        Process? parent = null;
        try
        {
            parent = Process.GetProcessById(ownerId);
            parent.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            parent?.Dispose();
            Exit();
            return;
        }

        var window = new SettingsWindow(Path.GetFullPath(arguments[1]), Path.GetFullPath(arguments[2]), owner);
        _window = window;
        var dispatcher = window.DispatcherQueue;
        parent.Exited += (_, _) => dispatcher.TryEnqueue(() => _window?.Close());
        window.Closed += (_, _) =>
        {
            _window = null;
            parent.Dispose();
        };
        if (parent.HasExited) window.Close();
        else window.Activate();
    }

}
