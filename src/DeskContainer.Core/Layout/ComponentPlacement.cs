namespace DeskContainer.Core;

public sealed record ComponentPlacement(string MonitorId, double X, double Y, double Width, double Height)
{
    public static ComponentPlacement Store(LayoutRect bounds, LayoutMonitor monitor)
    {
        double scale = 96d / monitor.Dpi;
        return new(monitor.Id, (bounds.Left - monitor.WorkArea.Left) * scale,
            (bounds.Top - monitor.WorkArea.Top) * scale, bounds.Width * scale, bounds.Height * scale);
    }

    public LayoutRect Restore(LayoutMonitor monitor)
    {
        int Pixels(double dip) => LayoutScale.ToPixels(dip, monitor.Dpi);
        var area = monitor.WorkArea;
        return Fit(new(area.Left + Pixels(X), area.Top + Pixels(Y),
            Pixels(Math.Max(240, Width)), Pixels(Math.Max(160, Height))), area);
    }

    public static LayoutRect Fit(LayoutRect bounds, LayoutRect area)
    {
        int width = Math.Min(bounds.Width, area.Width), height = Math.Min(bounds.Height, area.Height);
        return new(Math.Clamp(bounds.Left, area.Left, area.Right - width),
            Math.Clamp(bounds.Top, area.Top, area.Bottom - height), width, height);
    }

    public static LayoutRect LimitResize(LayoutRect start, LayoutRect proposed, LayoutRect area,
        IReadOnlyList<LayoutRect> groups, int gap)
    {
        var result = proposed with
        {
            Left = Math.Max(proposed.Left, area.Left), Top = Math.Max(proposed.Top, area.Top),
            Right = Math.Min(proposed.Right, area.Right), Bottom = Math.Min(proposed.Bottom, area.Bottom),
        };
        foreach (var group in groups)
        {
            if (!result.Overlaps(group)) continue;
            // Trim only the moving edge. A group already closer than the gap must not shrink the initial size.
            var x = result;
            var y = result;
            if (start.Right <= group.Left) x = x with { Right = Math.Max(start.Right, group.Left - gap) };
            if (start.Left >= group.Right) x = x with { Left = Math.Min(start.Left, group.Right + gap) };
            if (start.Bottom <= group.Top) y = y with { Bottom = Math.Max(start.Bottom, group.Top - gap) };
            if (start.Top >= group.Bottom) y = y with { Top = Math.Min(start.Top, group.Bottom + gap) };
            result = x == result ? y : y == result || result.Width - x.Width <= result.Height - y.Height ? x : y;
        }
        return result;
    }

    // The closest free position on either axis is the requested coordinate or a group edge.
    public static LayoutRect? FindFree(LayoutRect preferred, LayoutRect area, IReadOnlyList<LayoutRect> groups, int gap)
    {
        var origin = Fit(preferred, area);
        if (!groups.Any(origin.Overlaps)) return origin;
        var xs = new HashSet<int> { origin.Left };
        var ys = new HashSet<int> { origin.Top };
        foreach (var group in groups)
        {
            xs.Add(group.Left - origin.Width - gap);
            xs.Add(group.Right + gap);
            ys.Add(group.Top - origin.Height - gap);
            ys.Add(group.Bottom + gap);
        }

        LayoutRect? best = null;
        long distance = long.MaxValue;
        foreach (int x in xs)
        foreach (int y in ys)
        {
            var candidate = new LayoutRect(x, y, origin.Width, origin.Height);
            if (Fit(candidate, area) != candidate) continue;
            long dx = x - origin.Left, dy = y - origin.Top;
            long score = dx * dx + dy * dy;
            if (score >= distance || groups.Any(candidate.Overlaps)) continue;
            distance = score;
            best = candidate;
        }
        return best ?? (gap > 0 ? FindFree(origin, area, groups, 0) : null);
    }
}
