using System.Diagnostics;
using System.Globalization;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Xaml;

namespace DeskContainer.Settings;

public sealed partial class App : Application
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly nint _owner;
    private readonly Process _parent;
    private readonly AppSettings _settings;
    private readonly string? _notice;
    private readonly bool _showGeneral;
    private SettingsWindow? _window;

    internal App(string configPath, string layoutPath, nint owner, Process parent, bool showGeneral)
    {
        _showGeneral = showGeneral;
        UnhandledException += (_, args) =>
            Windows.CrashDiagnostics.Record($"WinUI {args.Message}", args.Exception);
        _configPath = Path.GetFullPath(configPath);
        _layoutPath = Path.GetFullPath(layoutPath);
        _owner = owner;
        _parent = parent;
        _settings = AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(_configPath)!, out _notice);
        string systemLanguage;
        try { systemLanguage = CultureInfo.GetCultureInfo(Win32.GetUserDefaultUILanguage()).Name; }
        catch (CultureNotFoundException) { systemLanguage = string.Empty; }
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride =
            SettingsLanguages.Resolve(_settings.SettingsLanguage, systemLanguage);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (_parent.HasExited)
        {
            Exit();
            return;
        }

        var window = new SettingsWindow(_configPath, _layoutPath, _owner, _settings, _notice);
        _window = window;
        if (_showGeneral) window.ShowGeneral();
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
