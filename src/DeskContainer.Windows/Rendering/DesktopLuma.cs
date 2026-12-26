using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static partial class DesktopLuma
{
    // Read the desktop once, then sample the local bitmap without further display round trips.
    public static int? ReadRow(int x, int y, int width)
    {
        if (width <= 0) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        nint memory = 0, bitmap = 0, previous = 0;
        try
        {
            memory = Win32.CreateCompatibleDc(screen);
            if (memory == 0) return null;
            bitmap = CreateCompatibleBitmap(screen, width, 1);
            if (bitmap == 0) return null;
            previous = Win32.SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) return null;
            const uint copy = 0x00CC0020 | 0x40000000; // SRCCOPY | CAPTUREBLT
            if (BitBlt(memory, 0, 0, width, 1, screen, x, y, copy) == 0) return null;

            Span<int> samples = stackalloc int[9];
            for (int i = 0; i < samples.Length; i++)
            {
                uint rgb = GetPixel(memory, (2 * i + 1) * width / (2 * samples.Length), 0);
                if (rgb == uint.MaxValue) return null;
                samples[i] = Luma(rgb);
            }
            samples.Sort();
            return samples[samples.Length / 2];
        }
        finally
        {
            if (previous != 0 && previous != -1) Win32.SelectObject(memory, previous);
            if (bitmap != 0) Win32.DeleteObject(bitmap);
            if (memory != 0) Win32.DeleteDc(memory);
            ReleaseDC(0, screen);
        }
    }

    // Rec. 709 luma on gamma-encoded COLORREF channels (0x00BBGGRR).
    internal static int Luma(uint rgb) =>
        (int)((2126 * (rgb & 255) + 7152 * ((rgb >> 8) & 255) + 722 * ((rgb >> 16) & 255) + 5000) / 10000);

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial uint GetPixel(nint dc, int x, int y);
    [LibraryImport("gdi32.dll")] private static partial int BitBlt(nint dst, int x, int y, int width, int height,
        nint src, int sx, int sy, uint op);
}
