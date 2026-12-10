namespace DeskContainer.Core;

public readonly record struct LayoutRect
{
    public LayoutRect(int x, int y, int width, int height)
    {
        Left = x;
        Top = y;
        Right = x + width;
        Bottom = y + height;
    }

    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public GridPoint Center => new(Left + Width / 2, Top + Height / 2);

    public bool Contains(GridPoint point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;

    public bool Overlaps(LayoutRect other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public LayoutRect CenteredWindow(int preferredWidth, int preferredHeight, int margin)
    {
        int width = Math.Min(preferredWidth, Math.Max(1, Width - 2 * margin));
        int height = Math.Min(preferredHeight, Math.Max(1, Height - 2 * margin));
        return new(Left + (Width - width) / 2, Top + (Height - height) / 2, width, height);
    }
}

public sealed record LayoutMonitor(string Id, LayoutRect WorkArea, uint Dpi, bool Primary);

public static class LayoutScale
{
    public static int ToPixels(double dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);
}
