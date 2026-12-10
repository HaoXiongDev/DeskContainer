using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

public sealed partial class DesktopSelectionTheme : SafeHandleZeroOrMinusOneIsInvalid
{
    private const int ListItem = 1, Selected = 3, SystemHighlight = 13;

    private DesktopSelectionTheme(nint theme) : base(ownsHandle: true) => SetHandle(theme);

    public static DesktopSelectionTheme Open(nint window, uint dpi) =>
        new(OpenThemeDataForDpi(window, "ItemsView::ListView;Explorer::ListView;ListView", dpi));

    public void Draw(nint dc, in Win32.Rect bounds)
    {
        if (!IsInvalid && DrawThemeBackground(this, dc, ListItem, Selected, in bounds, 0) >= 0) return;
        Win32.FillRect(dc, in bounds, GetSysColorBrush(SystemHighlight));
    }

    protected override bool ReleaseHandle() => CloseThemeData(handle) >= 0;

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenThemeDataForDpi(nint window, string classes, uint dpi);

    [LibraryImport("uxtheme.dll")]
    private static partial int DrawThemeBackground(DesktopSelectionTheme theme, nint dc, int part, int state, in Win32.Rect bounds, nint clip);

    [LibraryImport("uxtheme.dll")]
    private static partial int CloseThemeData(nint theme);

    [LibraryImport("user32.dll")]
    private static partial nint GetSysColorBrush(int index);
}
