using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Paint and hit testing use the same client rectangles, independent of screen position.
internal sealed class GroupItemGrid(Func<string, DesktopItemVisual?> findVisual)
{
    public const int HeaderHeight = 40;
    private const int Padding = 4;
    private const int ScrollGutter = 7;
    private const int CellWidth = 62;
    private const int IconSize = 48;
    private const int LabelTop = IconSize + 4;
    private const int CellHeight = LabelTop + 16;
    private int _firstRow;
    public string? Selected { get; private set; }

    public void Select(string? name) => Selected = name;

    public void Reset() => _firstRow = 0;

    public static int MinimumHeight(int count, Func<int, int> scale) =>
        count == 0 ? scale(100) : HeightForRows(1, scale);

    private static int HeightForRows(int rows, Func<int, int> scale) =>
        scale(HeaderHeight + Padding) + rows * scale(CellHeight) + scale(Padding);

    private static GroupGrid Measure(int count, Win32.Rect client, Func<int, int> scale) =>
        GroupGrid.Measure(count, client.Width - 2 * scale(Padding) - scale(ScrollGutter),
            client.Height - scale(HeaderHeight + Padding) - scale(Padding), scale(CellWidth), scale(CellHeight));

    public static Win32.Point Fit(int count, Win32.Rect client, Win32.Rect workArea, Func<int, int> scale)
    {
        var grid = Measure(count, client, scale);
        int width = 2 * scale(Padding) + Math.Min(count, grid.Columns) * scale(CellWidth) + scale(ScrollGutter);
        int maxHeight = Math.Max(0, workArea.Height - scale(HeaderHeight + Padding) - scale(Padding));
        int rows = Math.Min(grid.Rows, maxHeight / scale(CellHeight));
        return new(Math.Max(scale(140), width), Math.Max(MinimumHeight(count, scale), HeightForRows(rows, scale)));
    }

    public string? Hit(Win32.Point point, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale)
    {
        var grid = Measure(members.Count, client, scale);
        int x = point.X - scale(Padding), y = point.Y - scale(HeaderHeight + Padding);
        if (x < 0 || y < 0 || x >= client.Width - 2 * scale(Padding) - scale(ScrollGutter) ||
            y >= client.Height - scale(HeaderHeight + Padding) - scale(Padding)) return null;
        int row = y / scale(CellHeight);
        if (row >= grid.VisibleRows) return null;
        int index = grid.IndexAt(x / scale(CellWidth), row + Math.Min(_firstRow, grid.LastFirstRow));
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

    public void Paint(nint dc, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale, bool light, uint textColor, bool textMask)
    {
        var grid = Measure(members.Count, client, scale);
        _firstRow = Math.Min(_firstRow, grid.LastFirstRow);
        int first = _firstRow * grid.Columns;
        int last = Math.Min(members.Count, first + grid.VisibleRows * grid.Columns);
        int cellWidth = scale(CellWidth), cellHeight = scale(CellHeight);
        int iconSize = scale(IconSize), labelTop = scale(LabelTop);
        nint font = Win32.CreateFont(-scale(11), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        nint previous = Win32.SelectObject(dc, font);
        try
        {
            Win32.SetBkMode(dc, 1);
            for (int index = first; index < last; index++)
            {
                string name = members[index];
                var cell = grid.CellOf(index);
                int x = scale(Padding) + cell.X * cellWidth;
                int y = scale(HeaderHeight + Padding) + (cell.Y - _firstRow) * cellHeight;
                if (!textMask && string.Equals(name, Selected, StringComparison.OrdinalIgnoreCase))
                    Fill(dc, new(x, y, cellWidth, cellHeight), light ? 0xEAD7BAu : 0x63513Cu);

                var visual = findVisual(name);
                string label = visual?.DisplayName ?? Path.GetFileName(name);
                if (visual is not null)
                {
                    if (!textMask)
                        Win32.DrawIconEx(dc, x + (cellWidth - iconSize) / 2, y + scale(2), visual.Icon, iconSize, iconSize, 0, 0, 3);
                }
                else
                {
                    var placeholder = new Win32.Rect(x, y, cellWidth, iconSize);
                    Win32.SetTextColor(dc, textColor);
                    Win32.DrawText(dc, "·", -1, ref placeholder, 0x25);
                }
                var text = new Win32.Rect(x + scale(2), y + labelTop, cellWidth - scale(4), cellHeight - labelTop);
                Win32.SetTextColor(dc, textColor);
                Win32.DrawText(dc, label, -1, ref text, 0x8825);
            }
            if (!textMask && grid.LastFirstRow > 0)
            {
                int trackHeight = Math.Max(1, client.Height - scale(HeaderHeight + 2 * Padding));
                int thumbHeight = Math.Min(trackHeight, Math.Max(scale(10), trackHeight * grid.VisibleRows / grid.Rows));
                int thumbY = scale(HeaderHeight + Padding) + (trackHeight - thumbHeight) * _firstRow / grid.LastFirstRow;
                Fill(dc, new(client.Right - scale(Padding + ScrollGutter), thumbY, scale(3), thumbHeight), 0x929190);
            }
        }
        finally { Win32.SelectObject(dc, previous); Win32.DeleteObject(font); }
    }

    private static void Fill(nint dc, Win32.Rect bounds, uint color)
    {
        nint brush = Win32.CreateSolidBrush(color);
        try { Win32.FillRect(dc, in bounds, brush); }
        finally { Win32.DeleteObject(brush); }
    }
}
