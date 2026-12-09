namespace DeskContainer.Core;

/// <summary>A row-major grid whose origin is local to a group.</summary>
public readonly record struct GroupGrid(int Count, int Columns, int VisibleRows)
{
    public int Rows => Count == 0 ? 0 : (Count - 1) / Columns + 1;
    public int LastFirstRow => Math.Max(0, Rows - VisibleRows);

    public static GroupGrid Measure(int count, int width, int height, int cellWidth, int cellHeight) =>
        new(count, Math.Max(1, width / cellWidth), Math.Max(1, height / cellHeight));

    public GridPoint CellOf(int index) => new(index % Columns, index / Columns);

    public int IndexAt(int column, int row)
    {
        if (column < 0 || column >= Columns || row < 0 || row >= Rows) return -1;
        int index = row * Columns + column;
        return index < Count ? index : -1;
    }
}

public readonly record struct GroupGridLayout(int IconSize, int CellWidth, int CellHeight)
{
    public const int HeaderHeight = 40;
    private const int Padding = 4;
    private const int ScrollGutter = 7;

    public static GroupGridLayout Create(double iconSizeDip, uint dpi, int lineHeight)
    {
        int iconSize = LayoutScale.ToPixels(iconSizeDip, dpi);
        return new(iconSize, Math.Max(LayoutScale.ToPixels(76, dpi), iconSize + LayoutScale.ToPixels(12, dpi)),
            iconSize + LayoutScale.ToPixels(8, dpi) + 2 * lineHeight);
    }

    public GridPoint MinimumSize(int count, Func<int, int> scale) => count == 0
        ? new(scale(140), scale(100))
        : new(Math.Max(scale(140), 2 * scale(Padding) + scale(ScrollGutter) + CellWidth),
            scale(HeaderHeight + Padding) + CellHeight + scale(Padding));

    public GroupGrid Measure(int count, LayoutRect client, Func<int, int> scale) =>
        GroupGrid.Measure(count, client.Width - 2 * scale(Padding) - scale(ScrollGutter),
            client.Height - scale(HeaderHeight + Padding) - scale(Padding), CellWidth, CellHeight);

    public GridPoint Fit(int count, LayoutRect client, LayoutRect workArea, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int width = 2 * scale(Padding) + Math.Min(count, grid.Columns) * CellWidth + scale(ScrollGutter);
        int verticalInsets = scale(HeaderHeight + Padding) + scale(Padding);
        int maxHeight = Math.Max(0, workArea.Height - verticalInsets);
        int rows = Math.Min(grid.Rows, maxHeight / CellHeight);
        var minimum = MinimumSize(count, scale);
        return new(Math.Max(minimum.X, width), Math.Max(minimum.Y, verticalInsets + rows * CellHeight));
    }

    public int Hit(GridPoint point, LayoutRect client, int count, int firstRow, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int x = point.X - scale(Padding), y = point.Y - scale(HeaderHeight + Padding);
        if (x < 0 || y < 0 || x >= client.Width - 2 * scale(Padding) - scale(ScrollGutter) ||
            y >= client.Height - scale(HeaderHeight + Padding) - scale(Padding)) return -1;
        int row = y / CellHeight;
        return row >= grid.VisibleRows ? -1 : grid.IndexAt(x / CellWidth, row + Math.Min(firstRow, grid.LastFirstRow));
    }

    public int? ScrollRowAt(GridPoint point, LayoutRect client, int count, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int left = client.Right - scale(Padding) - scale(ScrollGutter);
        int top = scale(HeaderHeight + Padding);
        int height = client.Height - top - scale(Padding);
        if (grid.LastFirstRow == 0 || point.X < left || point.X >= client.Right - scale(Padding) ||
            point.Y < top || point.Y >= top + height) return null;
        return (int)Math.Round((point.Y - top) * grid.LastFirstRow / (double)Math.Max(1, height - 1));
    }

    public LayoutRect CellBounds(GroupGrid grid, int index, int firstRow, Func<int, int> scale)
    {
        var cell = grid.CellOf(index);
        int x = scale(Padding) + cell.X * CellWidth;
        int y = scale(HeaderHeight + Padding) + (cell.Y - firstRow) * CellHeight;
        return new(x, y, CellWidth, CellHeight);
    }

    public static LayoutRect? ScrollThumb(GroupGrid grid, LayoutRect client, int firstRow, Func<int, int> scale)
    {
        if (grid.LastFirstRow == 0) return null;
        int trackHeight = Math.Max(1, client.Height - scale(HeaderHeight + 2 * Padding));
        int thumbHeight = Math.Min(trackHeight, Math.Max(scale(10), trackHeight * grid.VisibleRows / grid.Rows));
        int thumbY = scale(HeaderHeight + Padding) + (trackHeight - thumbHeight) * firstRow / grid.LastFirstRow;
        return new(client.Right - scale(Padding + ScrollGutter), thumbY, scale(3), thumbHeight);
    }
}
