using DeskContainer.Windows;

namespace DeskContainer.Probe;

internal static class SurfaceDpiProbe
{
    public const string Switch = "--verify-surface-dpi";

    public static int Run()
    {
        nint previous = Win32.SetThreadDpiAwarenessContext(-4); // Per-monitor DPI awareness v2
        if (previous == 0) throw new InvalidOperationException("Cannot enable per-monitor DPI awareness.");
        try
        {
            using var ole = new OleApartment();
            var monitors = DesktopCoordinates.GetMonitors();
            bool passed = true;
            foreach (var monitor in monitors)
            {
                var bounds = BoundsOn(monitor);
                using var window = new DesktopSurfaceWindow("DeskContainer DPI probe", 0x08000080, bounds, 0,
                    (_, _, _) => null, error => Console.Error.WriteLine(error));
                using var marker = new CompositionCanvas();
                marker.Attach(window.Surface);
                marker.Draw(96, 96, ink => ink.Fill(new(0, 0, 96, 96), 0xFFFFFFFF));
                Win32.ShowWindow(window.Handle, 4);
                passed &= Verify(window, marker, monitor, bounds, "startup");
                foreach (var target in monitors.Where(target => target.Dpi != monitor.Dpi))
                {
                    bounds = BoundsOn(target);
                    if (Win32.SetWindowPos(window.Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14) == 0)
                        throw new InvalidOperationException("Cannot move the probe to the other monitor.");
                    passed &= Verify(window, marker, target, bounds, "move");
                }
            }
            return passed ? 0 : 1;
        }
        finally { Win32.SetThreadDpiAwarenessContext(previous); }
    }

    private static Win32.Rect BoundsOn(DesktopMonitor monitor) =>
        new(monitor.WorkArea.Left + 32, monitor.WorkArea.Top + 32, 319, 241);

    private static bool Verify(DesktopSurfaceWindow window, CompositionCanvas marker, DesktopMonitor monitor, Win32.Rect requested, string stage)
    {
        var frame = window.WhenRendered();
        long deadline = Environment.TickCount64 + 3000;
        while (!frame.IsCompleted && Environment.TickCount64 < deadline)
        {
            while (Win32.PeekMessage(out var message, 0, 0, 0, 1) != 0)
            {
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            Thread.Sleep(1);
        }
        uint dpi = Win32.GetDpiForWindow(window.Handle);
        if (Win32.GetWindowRect(window.Handle, out var nativeBounds) == 0)
            throw new InvalidOperationException("Cannot read the native probe window.");
        var markerSize = marker.Visual.Size;
        var islandSize = window.ContentSize;
        Console.WriteLine($"{stage} at {monitor.Dpi} DPI: HWND {dpi}, native {nativeBounds.Width}x{nativeBounds.Height}, " +
            $"composition {islandSize}, marker {markerSize}.");
        return frame.IsCompletedSuccessfully && dpi == monitor.Dpi && (stage != "startup" || nativeBounds.Equals(requested)) &&
            islandSize.X == nativeBounds.Width && islandSize.Y == nativeBounds.Height &&
            markerSize.X == 96 && markerSize.Y == 96;
    }
}
