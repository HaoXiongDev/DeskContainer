namespace DeskContainer.Core;

public sealed class DesktopLayout
{
    public int SchemaVersion { get; set; } = 1;
    public List<DesktopGroup> Groups { get; set; } = [];
}

public sealed class DesktopGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "新分组";
    public string MonitorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 420;
    public double Height { get; set; } = 340;
    public List<string> Members { get; set; } = [];
}

public readonly record struct GridPoint(int X, int Y);

public static class GroupLayout
{
    // The caller supplies all values in one coordinate space.
    public static IReadOnlyList<GridPoint> Arrange(int count, int left, int top, int width, int height, int spacingX, int spacingY)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfLessThan(spacingX, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(spacingY, 1);
        int columns = width / spacingX;
        int rows = height / spacingY;
        if (columns < 1 || rows < 1 || (long)columns * rows < count)
        {
            throw new InvalidOperationException("分组空间不足，请扩大分组后重试。");
        }

        var positions = new GridPoint[count];
        for (int index = 0; index < count; index++)
        {
            positions[index] = new GridPoint(left + index % columns * spacingX, top + index / columns * spacingY);
        }
        return positions;
    }
}
