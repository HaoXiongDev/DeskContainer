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
