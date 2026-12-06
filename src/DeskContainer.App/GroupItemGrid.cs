using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Paint and hit testing use the same client rectangles, independent of screen position.
internal sealed class GroupItemGrid(Func<string, DesktopItemVisual?> findVisual, GroupItemGrid.Metrics metrics)
{
    public const int HeaderHeight = 40;
    private const int Padding = 4;
    private const int ScrollGutter = 7;
    private int _firstRow;
    public string? Selected { get; private set; }
    public Metrics Layout { get; set; } = metrics;

    internal readonly record struct Metrics(int IconSize, int CellWidth, int CellHeight, DesktopIconFont Font)
    {
        public static Metrics Create(double sizeDip, uint dpi, DesktopIconFont font)
        {
            int Scale(int value) => (int)Math.Round(value * dpi / 96d);
            int iconSize = (int)Math.Round(sizeDip * dpi / 96d);
            return new(iconSize, Math.Max(Scale(76), iconSize + Scale(12)),
                iconSize + Scale(8) + 2 * font.LineHeight, font);
        }

        public Win32.Point MinimumSize(int count, Func<int, int> scale) => count == 0
            ? new(scale(140), scale(100))
            : new(Math.Max(scale(140), 2 * scale(Padding) + scale(ScrollGutter) + CellWidth),
                scale(HeaderHeight + Padding) + CellHeight + scale(Padding));
    }

    public void Select(string? name) => Selected = name;

    public void Reset() => _firstRow = 0;

    private GroupGrid Measure(int count, Win32.Rect client, Func<int, int> scale) =>
        GroupGrid.Measure(count, client.Width - 2 * scale(Padding) - scale(ScrollGutter),
            client.Height - scale(HeaderHeight + Padding) - scale(Padding), Layout.CellWidth, Layout.CellHeight);

    public Win32.Point Fit(int count, Win32.Rect client, Win32.Rect workArea, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int width = 2 * scale(Padding) + Math.Min(count, grid.Columns) * Layout.CellWidth + scale(ScrollGutter);
        int verticalInsets = scale(HeaderHeight + Padding) + scale(Padding);
        int maxHeight = Math.Max(0, workArea.Height - verticalInsets);
        int rows = Math.Min(grid.Rows, maxHeight / Layout.CellHeight);
        var minimum = Layout.MinimumSize(count, scale);
        return new(Math.Max(minimum.X, width), Math.Max(minimum.Y, verticalInsets + rows * Layout.CellHeight));
    }

    public string? Hit(Win32.Point point, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale)
    {
        var grid = Measure(members.Count, client, scale);
        int x = point.X - scale(Padding), y = point.Y - scale(HeaderHeight + Padding);
        if (x < 0 || y < 0 || x >= client.Width - 2 * scale(Padding) - scale(ScrollGutter) ||
            y >= client.Height - scale(HeaderHeight + Padding) - scale(Padding)) return null;
        int row = y / Layout.CellHeight;
        if (row >= grid.VisibleRows) return null;
        int index = grid.IndexAt(x / Layout.CellWidth, row + Math.Min(_firstRow, grid.LastFirstRow));
        return index < 0 ? null : members[index];
    }

    public void Scroll(int rows, Win32.Rect client, int count, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        _firstRow = Math.Clamp(Math.Min(_firstRow, grid.LastFirstRow) + rows, 0, grid.LastFirstRow);
    }

    public bool TryScrollTo(Win32.Point point, Win32.Rect client, int count, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int left = client.Right - scale(Padding) - scale(ScrollGutter);
        int top = scale(HeaderHeight + Padding);
        int height = client.Height - top - scale(Padding);
        if (grid.LastFirstRow == 0 || point.X < left || point.X >= client.Right - scale(Padding) ||
            point.Y < top || point.Y >= top + height) return false;
        _firstRow = (int)Math.Round((point.Y - top) * grid.LastFirstRow / (double)Math.Max(1, height - 1));
        return true;
    }

    public void Paint(nint dc, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale, bool light)
    {
        var grid = Measure(members.Count, client, scale);
        _firstRow = Math.Min(_firstRow, grid.LastFirstRow);
        int first = _firstRow * grid.Columns;
        int last = Math.Min(members.Count, first + grid.VisibleRows * grid.Columns);
        var (_, cellWidth, cellHeight, font) = Layout;
        nint previous = Win32.SelectObject(dc, font.DangerousGetHandle());
        try
        {
            Win32.SetBkMode(dc, 1);
            for (int index = first; index < last; index++)
            {
                string name = members[index];
                var cell = grid.CellOf(index);
                int x = scale(Padding) + cell.X * cellWidth;
                int y = scale(HeaderHeight + Padding) + (cell.Y - _firstRow) * cellHeight;
                if (string.Equals(name, Selected, StringComparison.OrdinalIgnoreCase))
                    Fill(dc, new(x, y, cellWidth, cellHeight), light ? 0xEAD7BAu : 0x63513Cu);

                PaintIcon(dc, new(x, y, cellWidth, cellHeight), Layout, scale, name, findVisual(name));
            }
            if (grid.LastFirstRow > 0)
            {
                int trackHeight = Math.Max(1, client.Height - scale(HeaderHeight + 2 * Padding));
                int thumbHeight = Math.Min(trackHeight, Math.Max(scale(10), trackHeight * grid.VisibleRows / grid.Rows));
                int thumbY = scale(HeaderHeight + Padding) + (trackHeight - thumbHeight) * _firstRow / grid.LastFirstRow;
                Fill(dc, new(client.Right - scale(Padding + ScrollGutter), thumbY, scale(3), thumbHeight), 0x929190);
            }
        }
        finally { if (previous != 0) Win32.SelectObject(dc, previous); }
    }

    internal static void PaintIcon(nint dc, Win32.Rect cell, Metrics metrics, Func<int, int> scale,
        string name, DesktopItemVisual? visual)
    {
        int size = metrics.IconSize;
        if (visual is not null)
            Win32.DrawIconEx(dc, cell.Left + (cell.Width - size) / 2, cell.Top + scale(2), visual.Icon, size, size, 0, 0, 3);
        else
            DesktopIconFont.DrawLabel(dc, "·", new(cell.Left, cell.Top, cell.Width, size), 0x25, scale(1));
        var text = new Win32.Rect(cell.Left + scale(3), cell.Top + size + scale(4), cell.Width - scale(6),
            2 * metrics.Font.LineHeight);
        const uint labelFlags = 0x8811; // DT_CENTER | DT_WORDBREAK | DT_NOPREFIX | DT_END_ELLIPSIS
        DesktopIconFont.DrawLabel(dc, visual?.DisplayName ?? Path.GetFileName(name), text, labelFlags, scale(1));
    }

    internal static void Fill(nint dc, Win32.Rect bounds, uint color)
    {
        nint brush = Win32.CreateSolidBrush(color);
        try { Win32.FillRect(dc, in bounds, brush); }
        finally { Win32.DeleteObject(brush); }
    }
}
