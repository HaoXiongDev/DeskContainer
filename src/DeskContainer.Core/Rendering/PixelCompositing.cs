namespace DeskContainer.Core;

public static class PixelCompositing
{
    public static uint Composite(uint background, uint black, uint white, int backgroundAlpha,
        int shadowAlpha = 0, bool whiteShadow = false)
    {
        if (shadowAlpha == 0 && (black & 0xFFFFFF) == 0 && (white & 0xFFFFFF) == 0xFFFFFF)
        {
            uint alpha = (uint)backgroundAlpha;
            return (alpha << 24) | ((((background >> 16 & 255) * alpha + 127) / 255) << 16) |
                ((((background >> 8 & 255) * alpha + 127) / 255) << 8) | ((background & 255) * alpha + 127) / 255;
        }
        // GDI does not set alpha for every primitive. The difference between the same content
        // drawn on black and white gives its coverage, and black contains premultiplied RGB.
        int r = (int)(black & 255), g = (int)(black >> 8 & 255), b = (int)(black >> 16 & 255);
        int uncovered = Math.Clamp(Math.Min((int)(white & 255) - r,
            Math.Min((int)(white >> 8 & 255) - g, (int)(white >> 16 & 255) - b)), 0, 255);
        int shadow = (shadowAlpha * uncovered + 127) / 255;
        int backdrop = (backgroundAlpha * (uncovered - shadow) + 127) / 255;
        int a = 255 - uncovered + shadow + backdrop;
        return (uint)(a << 24) | Channel(b, 16) | Channel(g, 8) | Channel(r, 0);

        uint Channel(int foreground, int shift) =>
            (uint)Math.Min(a, foreground + (whiteShadow ? shadow : 0)
                + ((int)(background >> shift & 255) * backdrop + 127) / 255) << shift;
    }
}
