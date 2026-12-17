using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace DeskContainer.Settings;

public sealed partial class App : Application
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly nint _owner;
    private readonly Process _parent;
    private SettingsWindow? _window;

    internal App(string configPath, string layoutPath, nint owner, Process parent)
    {
        UnhandledException += (_, args) =>
            Windows.CrashDiagnostics.Record($"WinUI {args.Message}", args.Exception);
        _configPath = Path.GetFullPath(configPath);
        _layoutPath = Path.GetFullPath(layoutPath);
        _owner = owner;
        _parent = parent;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (_parent.HasExited)
        {
            Exit();
            return;
        }

        var window = new SettingsWindow(_configPath, _layoutPath, _owner);
        _window = window;
        var dispatcher = window.DispatcherQueue;
        void ParentExited(object? sender, EventArgs args) =>
            dispatcher.TryEnqueue(() => _window?.Close());

        window.Closed += (_, _) =>
        {
            _parent.Exited -= ParentExited;
            _window = null;
            Exit();
        };
        _parent.Exited += ParentExited;
        if (_parent.HasExited)
        {
            window.Close();
            return;
        }

        window.Activate();
    }
}
