using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Windows.Graphics;

namespace DeskContainer.Settings;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--enable-local-dumps"] or ["--disable-local-dumps"])
        {
            Environment.ExitCode = LocalDumps.Configure(args[0] == "--enable-local-dumps") ? 0 : 1;
            return;
        }

        CrashDiagnostics.Initialize();
        if (args.Length < 4 ||
            !nint.TryParse(args[2], CultureInfo.InvariantCulture, out nint owner) ||
            !int.TryParse(args[3], CultureInfo.InvariantCulture, out int ownerId))
        {
            return;
        }

        using var parent = OpenParent(ownerId);
        if (parent is null || parent.HasExited)
        {
            return;
        }

        string configPath = Path.GetFullPath(args[0]);
        string layoutPath = Path.GetFullPath(args[1]);
        bool showGeneral = args is [_, _, _, _, "--general"];

        WinRT.ComWrappersSupport.InitializeComWrappers();
        var settings = AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(configPath)!, out string? notice);
        string systemLanguage;
        try
        {
            systemLanguage = CultureInfo.GetCultureInfo(Win32.GetUserDefaultUILanguage()).Name;
        }
        catch (CultureNotFoundException)
        {
            systemLanguage = string.Empty;
        }

        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride =
            SettingsLanguages.Resolve(settings.SettingsLanguage, systemLanguage);

        ReactorApplication.OnUnhandledException = error =>
        {
            CrashDiagnostics.Record($"WinUI {error.Message}", error);
            return false;
        };
        ReactorApp.DefaultRenderErrorHandler = error =>
        {
            CrashDiagnostics.Record(
                $"Reactor {error.Source} ({error.ComponentName ?? "unknown"}): {error.Exception.Message}",
                error.Exception);
            return null;
        };

        var session = new SettingsSession(configPath, layoutPath, owner, parent, settings, notice, showGeneral);
        ReactorApp.Run(_ => LaunchSettingsWindow(session));
    }

    private static void LaunchSettingsWindow(SettingsSession session)
    {
        if (session.Parent.HasExited)
        {
            ReactorApp.Exit();
            return;
        }

        string iconPath = Path.Combine(AppContext.BaseDirectory, "DeskContainer.ico");
        var spec = new WindowSpec
        {
            Title = Strings.Get("WindowTitle"),
            Backdrop = BackdropChoice.Of(BackdropKind.Mica),
            TitleBarTheme = SettingsHelpers.ToTitleBarTheme(session.InitialSettings.ResolveAppearance().Theme),
            Icon = File.Exists(iconPath) ? WindowIcon.FromPath(iconPath) : null,
            ActivateOnOpen = false,
        };

        var window = ReactorApp.OpenWindow(spec, () => new SettingsApp(session));
        if (DesktopCoordinates.GetMonitorAtCursor() is { } monitor)
        {
            var workArea = monitor.WorkArea;
            var bounds = new LayoutRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height)
                .CenteredWindow(
                    LayoutScale.ToPixels(960, monitor.Dpi),
                    LayoutScale.ToPixels(690, monitor.Dpi),
                    LayoutScale.ToPixels(16, monitor.Dpi));
            window.AppWindow.MoveAndResize(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        }

        var dispatcher = ReactorApp.UIDispatcher ?? DispatcherQueue.GetForCurrentThread();
        void ParentExited(object? sender, EventArgs args) =>
            dispatcher.TryEnqueue(() => window.Close());

        window.Closed += (_, _) =>
        {
            session.Parent.Exited -= ParentExited;
            session.OnWindowClosed();
        };

        session.Parent.Exited += ParentExited;
        if (session.Parent.HasExited)
        {
            window.Close();
            return;
        }

        window.Activate();
    }

    private static Process? OpenParent(int processId)
    {
        Process? parent = null;
        try
        {
            parent = Process.GetProcessById(processId);
            parent.EnableRaisingEvents = true;
            return parent;
        }
        catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException)
        {
            parent?.Dispose();
            return null;
        }
    }
}
