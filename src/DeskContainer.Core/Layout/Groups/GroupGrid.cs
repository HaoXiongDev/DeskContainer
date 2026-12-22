namespace DeskContainer.Core;

/// <summary>A row-major grid whose origin is local to a group.</summary>
public readonly record struct GroupGrid(int Count, int Columns, int VisibleRows)
{
    internal int HorizontalOffset { get; init; }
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
    public const int MinimumWidthDip = 96;
    private const int Padding = 4;
    private const int ScrollGutter = 7;

    public static GroupGridLayout Create(double iconSizeDip, uint dpi, int lineHeight)
    {
        int iconSize = LayoutScale.ToPixels(iconSizeDip, dpi);
        return new(iconSize, Math.Max(LayoutScale.ToPixels(76, dpi), iconSize + LayoutScale.ToPixels(12, dpi)),
            iconSize + LayoutScale.ToPixels(8, dpi) + 2 * lineHeight);
    }

    public GridPoint MinimumSize(int count, Func<int, int> scale) => count == 0
        ? new(scale(MinimumWidthDip), scale(100))
        : new(Math.Max(scale(MinimumWidthDip), 2 * scale(Padding) + scale(ScrollGutter) + CellWidth),
            scale(HeaderHeight + Padding) + CellHeight + scale(Padding));

    public GroupGrid Measure(int count, LayoutRect client, Func<int, int> scale)
    {
        int padding = scale(Padding);
        int width = client.Width - 2 * padding;
        var grid = GroupGrid.Measure(count, width - scale(ScrollGutter),
            client.Height - scale(HeaderHeight + Padding) - padding, CellWidth, CellHeight);
        // Only the available width determines alignment. Adding items must not move the first column.
        return grid.Columns == 1
            ? grid with { HorizontalOffset = Math.Max(0, (width - CellWidth) / 2) }
            : grid;
    }

    public GroupGridViewport Viewport(int count, LayoutRect client, int offset, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int padding = scale(Padding);
        int top = scale(HeaderHeight + Padding);
        int gutter = scale(ScrollGutter);
        var clip = new LayoutRect(padding, top, Math.Max(0, client.Width - padding - gutter),
            Math.Max(0, client.Height - top - padding));
        int extent = grid.Rows * CellHeight;
        int limit = Math.Max(0, extent - clip.Height);
        return new(grid, clip, CellWidth, CellHeight, Math.Clamp(offset, 0, limit), limit, gutter);
    }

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
        int x = point.X - scale(Padding) - grid.HorizontalOffset, y = point.Y - scale(HeaderHeight + Padding);
        if (x < 0 || y < 0 || point.X >= client.Width - scale(ScrollGutter) ||
            y >= client.Height - scale(HeaderHeight + Padding) - scale(Padding)) return -1;
        return grid.IndexAt(x / CellWidth, y / CellHeight + Math.Min(firstRow, grid.LastFirstRow));
    }

    public int? ScrollRowAt(GridPoint point, LayoutRect client, int count, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int left = client.Right - scale(ScrollGutter);
        int top = scale(HeaderHeight + Padding);
        int height = client.Height - top - scale(Padding);
        if (grid.LastFirstRow == 0 || point.X < left || point.X >= client.Right ||
            point.Y < top || point.Y >= top + height) return null;
        return (int)Math.Round((point.Y - top) * grid.LastFirstRow / (double)Math.Max(1, height - 1));
    }

    public LayoutRect CellBounds(GroupGrid grid, int index, int firstRow, Func<int, int> scale)
    {
        var cell = grid.CellOf(index);
        int x = scale(Padding) + grid.HorizontalOffset + cell.X * CellWidth;
        int y = scale(HeaderHeight + Padding) + (cell.Y - firstRow) * CellHeight;
        return new(x, y, CellWidth, CellHeight);
    }

    public static LayoutRect? ScrollThumb(GroupGrid grid, LayoutRect client, int firstRow, Func<int, int> scale)
    {
        if (grid.LastFirstRow == 0) return null;
        int trackHeight = Math.Max(1, client.Height - scale(HeaderHeight + 2 * Padding));
        int thumbHeight = Math.Min(trackHeight, Math.Max(scale(10), trackHeight * grid.VisibleRows / grid.Rows));
        int thumbY = scale(HeaderHeight + Padding) + (trackHeight - thumbHeight) * firstRow / grid.LastFirstRow;
        return new(client.Right - (scale(ScrollGutter) + scale(3)) / 2, thumbY, scale(3), thumbHeight);
    }
}

/// <summary>Client-pixel coordinates shared by painting, scrolling and pointer input.</summary>
public readonly record struct GroupGridViewport(GroupGrid Grid, LayoutRect Clip, int CellWidth, int CellHeight,
    int Offset, int MaxOffset, int Gutter)
{
    public int FirstIndex => Offset / CellHeight * Grid.Columns;
    public int EndIndex => Clip.Height == 0 ? FirstIndex :
        Math.Min(Grid.Count, (Offset + Clip.Height + CellHeight - 1) / CellHeight * Grid.Columns);

    private int FirstColumnLeft => Clip.Left + Grid.HorizontalOffset;

    public int Hit(GridPoint point) => !Clip.Contains(point) || point.X < FirstColumnLeft ? -1 :
        Grid.IndexAt((point.X - FirstColumnLeft) / CellWidth, (point.Y - Clip.Top + Offset) / CellHeight);

    public LayoutRect CellBounds(int index)
    {
        var cell = Grid.CellOf(index);
        return new(FirstColumnLeft + cell.X * CellWidth, Clip.Top + cell.Y * CellHeight - Offset, CellWidth, CellHeight);
    }

    public int? ScrollOffsetAt(GridPoint point)
    {
        if (MaxOffset == 0 || point.X < Clip.Right || point.X >= Clip.Right + Gutter ||
            point.Y < Clip.Top || point.Y >= Clip.Bottom) return null;
        return (int)Math.Round((point.Y - Clip.Top) * (double)MaxOffset / Math.Max(1, Clip.Height - 1));
    }

    public LayoutRect? Thumb(Func<int, int> scale)
    {
        if (MaxOffset == 0 || Clip.Height == 0) return null;
        int height = Math.Clamp((int)Math.Round(Clip.Height * (double)Clip.Height / (Clip.Height + MaxOffset)),
            Math.Min(scale(10), Clip.Height), Clip.Height);
        int top = Clip.Top + (int)Math.Round((Clip.Height - height) * (double)Offset / MaxOffset);
        return new(Clip.Right + (Gutter - scale(3)) / 2, top, scale(3), height);
    }
}
