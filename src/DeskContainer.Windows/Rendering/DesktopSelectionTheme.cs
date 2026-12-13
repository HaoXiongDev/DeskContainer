using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;

namespace DeskContainer.Windows;

/// <summary>Renders the system desktop ListView selection background for a composition surface.</summary>
public sealed unsafe partial class DesktopSelectionTheme
{
    private readonly Dictionary<((int Width, int Height) Size, uint Dpi), CanvasBitmap?> _backgrounds = [];

    public void Invalidate()
    {
        foreach (var bitmap in _backgrounds.Values) bitmap?.Dispose();
        _backgrounds.Clear();
    }

    public uint Draw(CompositionInk ink, Win32.Rect bounds, uint dpi)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return 0xFFFFFFFF;
        var size = (bounds.Width, bounds.Height);
        var key = (size, dpi);
        if (!_backgrounds.TryGetValue(key, out var background))
        {
            if (_backgrounds.Count >= 16) Invalidate();
            background = Render(size, dpi);
            _backgrounds.Add(key, background);
        }
        if (background is not null)
        {
            ink.DrawBitmap(background, bounds);
            return 0xFFFFFFFF;
        }

        ink.Fill(bounds, SystemColor(13)); // COLOR_HIGHLIGHT for classic or high contrast themes.
        return SystemColor(14); // COLOR_HIGHLIGHTTEXT
    }

    private static CanvasBitmap? Render((int Width, int Height) size, uint dpi)
    {
        nint theme = OpenThemeDataForDpi(0, "Desktop::ListView", dpi);
        if (theme == 0) return null;
        nint dc = 0, dib = 0, previous = 0;
        try
        {
            dc = Win32.CreateCompatibleDc(0);
            if (dc == 0) return null;
            var header = new DibHeader { Size = (uint)sizeof(DibHeader), Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
            dib = CreateDibSection(dc, in header, 0, out nint address, 0, 0);
            if (dib == 0 || address == 0) return null;
            previous = Win32.SelectObject(dc, dib);
            if (previous == 0 || previous == -1) return null;

            int count = checked(size.Width * size.Height);
            var pixels = new Span<uint>((void*)address, count);
            var rect = new Win32.Rect(0, 0, size.Width, size.Height);
            const int listItem = 1, selected = 3;
            // UxTheme blends into its GDI destination. Two opaque backdrops recover the
            // themed pixels' alpha for composition over a translucent group and wallpaper.
            pixels.Fill(0xFF000000);
            if (DrawThemeBackground(theme, dc, listItem, selected, in rect, 0) < 0) return null;
            GdiFlush();
            uint[] black = pixels.ToArray();
            pixels.Fill(0xFFFFFFFF);
            if (DrawThemeBackground(theme, dc, listItem, selected, in rect, 0) < 0) return null;
            GdiFlush();
            for (int i = 0; i < count; i++)
            {
                uint color = black[i] & 0x00FFFFFF;
                int alpha = 255 - Math.Clamp((int)((pixels[i] >> 16) & 255) - (int)(color >> 16), 0, 255);
                pixels[i] = (uint)alpha << 24 | color;
            }

            return CompositionInk.CreateBitmap(MemoryMarshal.AsBytes(pixels).ToArray(), size.Width, size.Height, CanvasAlphaMode.Premultiplied);
        }
        finally
        {
            if (previous != 0 && previous != -1) Win32.SelectObject(dc, previous);
            if (dib != 0) Win32.DeleteObject(dib);
            if (dc != 0) Win32.DeleteDc(dc);
            CloseThemeData(theme);
        }
    }

    private static uint SystemColor(int index)
    {
        uint bgr = GetSysColor(index);
        return 0xFF000000 | ((bgr & 255) << 16) | (bgr & 0xFF00) | ((bgr >> 16) & 255);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenThemeDataForDpi(nint window, string classList, uint dpi);
    [LibraryImport("uxtheme.dll")] private static partial int CloseThemeData(nint theme);
    [LibraryImport("uxtheme.dll")]
    private static partial int DrawThemeBackground(nint theme, nint dc, int part, int state, in Win32.Rect bounds, nint clip);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection")]
    private static partial nint CreateDibSection(nint dc, in DibHeader header, uint usage, out nint pixels, nint section, uint offset);
    [LibraryImport("user32.dll")] private static partial uint GetSysColor(int index);
    [LibraryImport("gdi32.dll")] private static partial int GdiFlush();
}
