using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CrashDiagnostics.Initialize();
        if (DesktopTakeoverWatch.TryRun(args, out int watcherExit))
        {
            CrashDiagnostics.StampDumps();
            return watcherExit;
        }
        using var instance = new Mutex(true, @"Local\DeskContainer.App", out bool first);
        if (!first) return 0;
        try
        {
            bool startedAtSignIn = args is [SignInStartup.LaunchArgument];
            var settings = AppSettingsStore.LoadOrCreate(AppContext.BaseDirectory, out string? notice);
            if (startedAtSignIn && !settings.LaunchAtSignIn) return 0;
            using var application = new ApplicationHost(settings: settings, startedAtSignIn: startedAtSignIn);
            application.Run(notice);
            return 0;
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", "应用启动或运行失败。", exception);
            if (LocalDumps.Enabled == true) throw;
            DeskContainer.Windows.Win32.MessageBox(0, exception.Message, "DeskContainer", 0x10);
            return 1;
        }
        finally
        {
            AppLog.CloseAndFlush();
        }
    }
}
