namespace DeskContainer.Core;

public static class GroupPlacement
{
    public static LayoutMonitor MonitorFor(DesktopGroup group, IReadOnlyList<LayoutMonitor> monitors) =>
        monitors.FirstOrDefault(monitor => monitor.Id == group.MonitorId) ??
        monitors.FirstOrDefault(monitor => monitor.Primary) ?? monitors[0];

    public static LayoutRect RestoreBounds(DesktopGroup group, LayoutMonitor monitor, GridPoint minimum) =>
        RestoreBounds(group, monitor, minimum, keepTitleInWorkArea: false);

    public static LayoutRect RestoreBounds(DesktopGroup group, LayoutMonitor monitor, GridPoint minimum, bool keepTitleInWorkArea)
    {
        double scale = monitor.Dpi / 96d;
        var workArea = monitor.WorkArea;
        int width = Math.Min(workArea.Width, Math.Max(minimum.X, (int)Math.Round(group.Width * scale)));
        int height = Math.Min(workArea.Height, Math.Max(minimum.Y, (int)Math.Round(group.Height * scale)));
        int x = workArea.Left + (int)Math.Round(group.X * scale);
        int y = workArea.Top + (int)Math.Round(group.Y * scale);
        int visibleHeight = keepTitleInWorkArea ? Math.Min(height, LayoutScale.ToPixels(GroupGridLayout.HeaderHeight, monitor.Dpi)) : height;
        return new(Math.Clamp(x, workArea.Left, workArea.Right - width),
            Math.Clamp(y, workArea.Top, workArea.Bottom - visibleHeight), width, height);
    }

    public static void StoreBounds(DesktopGroup group, LayoutRect bounds, IReadOnlyList<LayoutMonitor> monitors) =>
        StoreBounds(group, bounds, monitors, bounds.Center);

    public static void StoreBounds(DesktopGroup group, LayoutRect bounds, IReadOnlyList<LayoutMonitor> monitors, GridPoint monitorPoint)
    {
        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains(monitorPoint)) ??
            monitors.First(m => m.Primary);
        double scale = monitor.Dpi / 96d;
        group.MonitorId = monitor.Id;
        group.X = (bounds.Left - monitor.WorkArea.Left) / scale;
        group.Y = (bounds.Top - monitor.WorkArea.Top) / scale;
        group.Width = Math.Max(GroupGridLayout.MinimumWidthDip, bounds.Width / scale);
        group.Height = Math.Max(100, bounds.Height / scale);
    }

    public static DesktopGroup Create(int count, NewGroupSettings defaults, GridPoint cursor,
        IReadOnlyList<LayoutMonitor> monitors)
    {
        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains(cursor)) ?? monitors[0];
        int offset = 40 + count % 5 * 28;
        return new()
        {
            Title = $"分组 {count + 1}",
            MonitorId = monitor.Id,
            X = offset,
            Y = offset,
            Width = defaults.WidthDip,
            Height = defaults.HeightDip,
        };
    }

    public static LayoutRect DragBounds(LayoutRect bounds, GridPoint origin, GridPoint pointer, double scale)
    {
        int x = pointer.X - (int)Math.Round((origin.X - bounds.Left) * scale);
        int y = pointer.Y - (int)Math.Round((origin.Y - bounds.Top) * scale);
        return new(x, y, (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
    }

    public static LayoutRect ResizeBounds(LayoutRect bounds, GridPoint delta, GridPoint minimum,
        GlowSide? horizontal, GlowSide? vertical)
    {
        if (horizontal == GlowSide.Left)
            bounds = bounds with { Left = Math.Min(bounds.Left + delta.X, bounds.Right - minimum.X) };
        if (horizontal == GlowSide.Right)
            bounds = bounds with { Right = Math.Max(bounds.Right + delta.X, bounds.Left + minimum.X) };
        if (vertical == GlowSide.Top)
            bounds = bounds with { Top = Math.Min(bounds.Top + delta.Y, bounds.Bottom - minimum.Y) };
        if (vertical == GlowSide.Bottom)
            bounds = bounds with { Bottom = Math.Max(bounds.Bottom + delta.Y, bounds.Top + minimum.Y) };
        return bounds;
    }
}
