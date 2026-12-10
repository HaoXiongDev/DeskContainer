namespace DeskContainer.Core;

public static class LooseIconGrid
{
    public static GroupGridLayout Measure(int iconSizeDip, double spacingXDip, double spacingYDip, uint dpi, int lineHeight)
    {
        int size = LayoutScale.ToPixels(iconSizeDip, dpi);
        int width = Math.Max(LayoutScale.ToPixels(spacingXDip, dpi), size + LayoutScale.ToPixels(12, dpi));
        int height = Math.Max(LayoutScale.ToPixels(spacingYDip, dpi), size + LayoutScale.ToPixels(8, dpi) + 2 * lineHeight);
        return new(size, width, height);
    }

    public static LayoutRect? FindSpace(LayoutRect area, LayoutRect preferred, IReadOnlyList<LayoutRect> occupied,
        bool align)
    {
        if (preferred.Width <= 0 || preferred.Height <= 0 || preferred.Width > area.Width || preferred.Height > area.Height)
            return null;

        int lastX = area.Right - preferred.Width, lastY = area.Bottom - preferred.Height;
        var clamped = new LayoutRect(Math.Clamp(preferred.Left, area.Left, lastX),
            Math.Clamp(preferred.Top, area.Top, lastY), preferred.Width, preferred.Height);
        if (!align && IsFree(clamped)) return clamped;

        LayoutRect? nearest = null;
        long distance = long.MaxValue;
        for (int x = area.Left; x <= lastX; x += preferred.Width)
            for (int y = area.Top; y <= lastY; y += preferred.Height)
            {
                var candidate = new LayoutRect(x, y, preferred.Width, preferred.Height);
                long dx = (long)x - clamped.Left, dy = (long)y - clamped.Top;
                long squared = dx * dx + dy * dy;
                if (squared >= distance || !IsFree(candidate)) continue;
                nearest = candidate;
                distance = squared;
            }

        return nearest;

        bool IsFree(LayoutRect cell) => !occupied.Any(cell.Overlaps);
    }
}
