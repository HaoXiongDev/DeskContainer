using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

public sealed partial class DesktopSelectionTheme : SafeHandleZeroOrMinusOneIsInvalid
{
    private const int ListItem = 1, Hot = 2, Selected = 3, SelectedNotFocused = 5, HotSelected = 6;
    private const int SystemButtonFace = 15;

    private DesktopSelectionTheme(nint theme) : base(ownsHandle: true) => SetHandle(theme);

    public static DesktopSelectionTheme Open(nint window, uint dpi) =>
        // Explorer's desktop uses its own ListView theme, separate from folder views.
        new(OpenThemeDataForDpi(window, "Desktop::ListView", dpi));

    public void Draw(nint dc, in Win32.Rect bounds) =>
        Draw(dc, in bounds, selected: true, active: true, hovered: false);

    public void Draw(nint dc, in Win32.Rect bounds, bool selected, bool active, bool hovered)
    {
        if (!selected && !hovered) return;
        int state = !selected ? Hot : !active ? SelectedNotFocused : hovered ? HotSelected : Selected;
        if (!IsInvalid && DrawThemeBackground(this, dc, ListItem, state, in bounds, 0) >= 0) return;
        if (selected) Win32.FillRect(dc, in bounds, GetSysColorBrush(SystemButtonFace));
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
