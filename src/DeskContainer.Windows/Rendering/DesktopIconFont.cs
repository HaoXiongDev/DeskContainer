using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopIconFont : SafeHandleZeroOrMinusOneIsInvalid
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        public fixed char FaceName[32];
    }

    [LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoForDpi(uint action, uint parameter, out LogFont font, uint flags, uint dpi);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")]
    private static partial nint CreateFontIndirect(in LogFont font);

    [LibraryImport("comctl32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DrawShadowText(nint dc, string text, uint length, ref Win32.Rect bounds,
        uint flags, uint textColor, uint shadowColor, int offsetX, int offsetY);

    public int LineHeight { get; }

    public DesktopIconFont(uint dpi) : base(ownsHandle: true)
    {
        if (SystemParametersInfoForDpi(0x001F, (uint)sizeof(LogFont), out var font, 0, dpi) != 0)
        {
            // Grayscale coverage keeps the text consistent when composited over the desktop.
            font.Quality = 4;
            SetHandle(CreateFontIndirect(in font));
        }
        if (IsInvalid)
            SetHandle(Win32.CreateFont(-(int)Math.Round(12 * dpi / 96d), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI"));

        int height = 0;
        nint dc = Win32.CreateCompatibleDc(0);
        if (dc != 0)
        {
            nint previous = Win32.SelectObject(dc, handle);
            try
            {
                var bounds = default(Win32.Rect);
                height = Win32.DrawText(dc, "Ag", 2, ref bounds, 0x0420); // DT_CALCRECT | DT_SINGLELINE
            }
            finally
            {
                if (previous != 0) Win32.SelectObject(dc, previous);
                Win32.DeleteDc(dc);
            }
        }
        LineHeight = height > 0 ? height : (int)Math.Round(16 * dpi / 96d);
    }

    public static void DrawLabel(nint dc, string label, Win32.Rect bounds, uint flags, int shadowOffset)
    {
        if (label.Length == 0) return;
        const uint white = 0xFFFFFF;
        if (DrawShadowText(dc, label, (uint)label.Length, ref bounds, flags, white, 0, shadowOffset, shadowOffset) != 0)
            return;
        var shadow = new Win32.Rect(bounds.Left + shadowOffset, bounds.Top + shadowOffset, bounds.Width, bounds.Height);
        Win32.SetTextColor(dc, 0);
        Win32.DrawText(dc, label, -1, ref shadow, flags);
        Win32.SetTextColor(dc, white);
        Win32.DrawText(dc, label, -1, ref bounds, flags);
    }

    protected override bool ReleaseHandle() => Win32.DeleteObject(handle) != 0;
}
