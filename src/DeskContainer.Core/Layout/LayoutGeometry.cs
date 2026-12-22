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

public sealed record LayoutMonitor(string Id, LayoutRect WorkArea, uint Dpi, bool Primary)
{
    public LayoutRect Bounds { get; init; } = WorkArea;
}

public static class LayoutScale
{
    public static int ToPixels(double dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);
}

public static class LayoutGeometry
{
    public static bool ContainsRoundedRect(float x, float y, float width, float height, float radius)
    {
        if (width <= 0 || height <= 0 || x < 0 || y < 0 || x >= width || y >= height)
        {
            return false;
        }

        if (radius <= 0)
        {
            return true;
        }

        float r = MathF.Min(radius, MathF.Min(width, height) / 2f);
        float dx = x < r ? r - x : x > width - r ? x - (width - r) : 0f;
        float dy = y < r ? r - y : y > height - r ? y - (height - r) : 0f;
        return dx == 0f || dy == 0f || dx * dx + dy * dy <= r * r;
    }
}
