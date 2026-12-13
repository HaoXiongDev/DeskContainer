using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Reads the Shell's icon-caption preferences without creating a GDI font.
public sealed unsafe partial class DesktopIconFont
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        public fixed char FaceName[32];
    }

    public string Family { get; }
    public int PixelSize { get; }
    public int Weight { get; }
    public int LineHeight { get; }

    public DesktopIconFont(uint dpi)
    {
        bool configured = SystemParametersInfoForDpi(0x001F, (uint)sizeof(LogFont), out var font, 0, dpi) != 0;
        Family = configured && font.FaceName[0] != '\0' ? new(font.FaceName) : "Segoe UI";
        PixelSize = configured && font.Height != 0 ? Math.Abs(font.Height) : Math.Max(1, (int)Math.Round(12 * dpi / 96d));
        Weight = configured && font.Weight != 0 ? font.Weight : 400;
        LineHeight = Math.Max(1, (int)Math.Ceiling(PixelSize * 1.25));
    }

    public bool Matches(DesktopIconFont other) =>
        string.Equals(Family, other.Family, StringComparison.Ordinal) &&
        PixelSize == other.PixelSize && Weight == other.Weight && LineHeight == other.LineHeight;

    [LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoForDpi(uint action, uint parameter, out LogFont font, uint flags, uint dpi);
}
