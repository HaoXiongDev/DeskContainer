using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal static class LayoutCoordinates
{
    public static LayoutRect ToLayout(this Win32.Rect bounds) =>
        new(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    public static Win32.Rect ToWin32(this LayoutRect bounds) =>
        new(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    public static GridPoint ToLayout(this Win32.Point point) => new(point.X, point.Y);

    public static Win32.Point ToWin32(this GridPoint point) => new(point.X, point.Y);

    public static LayoutMonitor ToLayout(this DesktopMonitor monitor) =>
        new(monitor.Id, monitor.WorkArea.ToLayout(), monitor.Dpi, monitor.Primary) { Bounds = monitor.Bounds.ToLayout() };
}
