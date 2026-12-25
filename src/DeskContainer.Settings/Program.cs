using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using DeskContainer.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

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

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(initialization =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
            _ = new App(args[0], args[1], owner, parent, args is [_, _, _, _, "--general"]);
        });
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
