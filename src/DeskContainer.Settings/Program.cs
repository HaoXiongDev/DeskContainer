using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace DeskContainer.Settings;

internal static class Program
{
    internal static nint Owner { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length < 4 ||
            !nint.TryParse(args[2], CultureInfo.InvariantCulture, out nint owner) ||
            !int.TryParse(args[3], CultureInfo.InvariantCulture, out int ownerId))
        {
            return;
        }

        Owner = owner;
        using var parent = OpenParent(ownerId);
        if (parent is null)
        {
            return;
        }

        var lifetime = new ClassicDesktopStyleApplicationLifetime { Args = args };
        AppBuilder.Configure<App>()
            .UseWin32()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .UseSkia()
            .UseHarfBuzz()
            .SetupWithLifetime(lifetime);

        parent.Exited += (_, _) => Dispatcher.UIThread.Post(() => lifetime.TryShutdown());
        if (parent.HasExited)
        {
            return;
        }

        lifetime.Start();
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
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            parent?.Dispose();
            return null;
        }
    }
}
