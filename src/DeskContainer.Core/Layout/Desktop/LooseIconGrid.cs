namespace DeskContainer.Core;

public static class LooseIconGrid
{
    public static int MeasureOriginY(LayoutRect area, int cellHeight, IEnumerable<LayoutRect> itemBounds)
    {
        if (cellHeight <= 0 || area.Width <= 0 || area.Height <= cellHeight) return 0;
        Dictionary<int, int>? counts = null;
        foreach (var item in itemBounds)
        {
            if (item.Width <= 0 || item.Width >= area.Width || item.Height <= 0 || item.Height > cellHeight) continue;
            if (!area.Contains(item.Center)) continue;
            int offset = ((item.Top - area.Top) % cellHeight + cellHeight) % cellHeight;
            counts ??= [];
            counts[offset] = counts.GetValueOrDefault(offset) + 1;
        }
        if (counts is null) return 0;
        return counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;
    }

    public static int GridStartY(LayoutRect area, int height, int originY)
    {
        if (height <= 0 || originY <= 0) return area.Top;
        int clamped = Math.Clamp(originY, 0, height - 1);
        return area.Top + clamped + height <= area.Bottom ? area.Top + clamped : area.Top;
    }

    public static LayoutRect? FindFirstSlot(LayoutRect area, int width, int height, IReadOnlyList<LayoutRect> occupied,
        int originY = 0)
    {
        if (width <= 0 || height <= 0) return null;
        int startY = GridStartY(area, height, originY);
        for (int x = area.Left; x <= area.Right - width; x += width)
            for (int y = startY; y <= area.Bottom - height; y += height)
            {
                var cell = new LayoutRect(x, y, width, height);
                if (!occupied.Any(cell.Overlaps)) return cell;
            }
        return null;
    }

    public static GroupGridLayout Measure(int iconSizeDip, double spacingXDip, double spacingYDip, uint dpi, int lineHeight)
    {
        int size = LayoutScale.ToPixels(iconSizeDip, dpi);
        int width = Math.Max(LayoutScale.ToPixels(spacingXDip, dpi), size + LayoutScale.ToPixels(12, dpi));
        int height = Math.Max(LayoutScale.ToPixels(spacingYDip, dpi), size + LayoutScale.ToPixels(8, dpi) + 2 * lineHeight);
        return new(size, width, height);
    }

    public static LayoutRect? FindSpace(LayoutRect area, LayoutRect preferred, IReadOnlyList<LayoutRect> occupied,
        bool align, int originY = 0)
    {
        if (preferred.Width <= 0 || preferred.Height <= 0 || preferred.Width > area.Width || preferred.Height > area.Height)
            return null;

        int lastX = area.Right - preferred.Width, lastY = area.Bottom - preferred.Height;
        var clamped = new LayoutRect(Math.Clamp(preferred.Left, area.Left, lastX),
            Math.Clamp(preferred.Top, area.Top, lastY), preferred.Width, preferred.Height);
        if (!align)
        {
            if (IsFree(clamped)) return clamped;
            // The nearest free rectangle is at the requested coordinate or touches an obstacle or a work-area edge.
            var xs = new HashSet<int> { clamped.Left, area.Left, lastX };
            var ys = new HashSet<int> { clamped.Top, area.Top, lastY };
            foreach (var obstacle in occupied)
            {
                if (!area.Overlaps(obstacle)) continue;
                xs.Add(Math.Clamp(obstacle.Left - preferred.Width, area.Left, lastX));
                xs.Add(Math.Clamp(obstacle.Right, area.Left, lastX));
                ys.Add(Math.Clamp(obstacle.Top - preferred.Height, area.Top, lastY));
                ys.Add(Math.Clamp(obstacle.Bottom, area.Top, lastY));
            }
            return FindNearest(xs.Order(), ys.Order());
        }

        int startY = GridStartY(area, preferred.Height, originY);
        var columns = Enumerable.Range(0, area.Width / preferred.Width).Select(column => area.Left + column * preferred.Width);
        var rows = Enumerable.Range(0, (area.Bottom - startY) / preferred.Height).Select(row => startY + row * preferred.Height);
        return FindNearest(columns, rows);

        LayoutRect? FindNearest(IEnumerable<int> xs, IEnumerable<int> ys)
        {
            LayoutRect? nearest = null;
            long distance = long.MaxValue;
            var candidateRows = ys.ToArray();
            foreach (int x in xs)
                foreach (int y in candidateRows)
                {
                    var candidate = new LayoutRect(x, y, preferred.Width, preferred.Height);
                    long dx = (long)x - clamped.Left, dy = (long)y - clamped.Top;
                    long squared = dx * dx + dy * dy;
                    if (squared >= distance || !IsFree(candidate)) continue;
                    nearest = candidate;
                    distance = squared;
                }
            return nearest;
        }

        bool IsFree(LayoutRect cell) => !occupied.Any(cell.Overlaps);
    }

    public static GridPoint AlignedDropOrigin(LayoutRect snappedAnchor, LayoutRect anchorOrigin, LayoutRect itemOrigin, double dpiRatio) =>
        new(snappedAnchor.Left + (int)Math.Round((itemOrigin.Left - anchorOrigin.Left) * dpiRatio),
            snappedAnchor.Top + (int)Math.Round((itemOrigin.Top - anchorOrigin.Top) * dpiRatio));
}
