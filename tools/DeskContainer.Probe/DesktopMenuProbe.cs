using DeskContainer.Windows;

namespace DeskContainer.Probe;

internal static class DesktopMenuProbe
{
    public const string Switch = "--verify-desktop-menu";

    public static int Run()
    {
        using var ole = new OleApartment();
        using var owner = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0,
            (_, _, _) => null, _ => { });
        using var desktop = DesktopShellSession.Open();
        Verify(extended: false);
        Verify(extended: true);
        return 0;

        void Verify(bool extended)
        {
            // Use an app-owned HWND, as the overlay does, and never invoke menu commands.
            using var shellMenu = desktop.CreateMenu([], owner.Handle);
            nint menu = Win32.CreatePopupMenu();
            if (menu == 0) throw new InvalidOperationException("Cannot create the desktop menu probe.");
            try
            {
                shellMenu.Populate(menu, extended);
                Console.WriteLine($"Desktop background menu populated (extended: {extended}).");
            }
            finally { Win32.DestroyMenu(menu); }
        }
    }
}
