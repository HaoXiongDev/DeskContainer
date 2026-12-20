namespace DeskContainer.Windows;

public static class DesktopMouse
{
    public const int LeftButton = 0x01, RightButton = 0x02; // VK_LBUTTON / VK_RBUTTON

    // SM_SWAPBUTTON reports the user swapped the physical buttons, so the primary button is the right one.
    public static bool IsSwapped => Win32.GetSystemMetrics(23) != 0;
    public static int PrimaryVirtualKey => IsSwapped ? RightButton : LeftButton;

    public static bool IsOutsideDragArea(Win32.Point origin, Win32.Point current, uint dpi)
    {
        int x = Math.Max(1, Win32.GetSystemMetricsForDpi(68, dpi)); // SM_CXDRAG
        int y = Math.Max(1, Win32.GetSystemMetricsForDpi(69, dpi)); // SM_CYDRAG
        return Math.Abs(current.X - origin.X) >= x || Math.Abs(current.Y - origin.Y) >= y;
    }

    public static bool TryGetScreenPoint(nint window, nint lParam, out Win32.Point point)
    {
        point = new(unchecked((short)lParam), unchecked((short)(lParam >> 16)));
        return Win32.ClientToScreen(window, ref point) != 0;
    }
}
