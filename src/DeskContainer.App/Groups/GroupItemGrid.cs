using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Paint and hit testing use the same client rectangles, independent of screen position.
internal sealed class GroupItemGrid(Func<string, DesktopItemVisual?> findVisual, GroupItemGrid.Metrics metrics)
{
    private int _firstRow;
    public string? Selected { get; private set; }
    public Metrics Layout { get; set; } = metrics;

    internal readonly record struct Metrics(GroupGridLayout Geometry, DesktopIconFont Font)
    {
        public static Metrics Create(double sizeDip, uint dpi, DesktopIconFont font) =>
            new(GroupGridLayout.Create(sizeDip, dpi, font.LineHeight), font);
    }

    public void Select(string? name) => Selected = name;

    public void Reset() => _firstRow = 0;

    public Win32.Point Fit(int count, Win32.Rect client, Win32.Rect workArea, Func<int, int> scale) =>
        Layout.Geometry.Fit(count, client.ToLayout(), workArea.ToLayout(), scale).ToWin32();

    public string? Hit(Win32.Point point, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale)
    {
        int index = Layout.Geometry.Hit(point.ToLayout(), client.ToLayout(), members.Count, _firstRow, scale);
        return index < 0 ? null : members[index];
    }

    public void Scroll(int rows, Win32.Rect client, int count, Func<int, int> scale)
    {
        var grid = Layout.Geometry.Measure(count, client.ToLayout(), scale);
        _firstRow = Math.Clamp(Math.Min(_firstRow, grid.LastFirstRow) + rows, 0, grid.LastFirstRow);
    }

    public bool TryScrollTo(Win32.Point point, Win32.Rect client, int count, Func<int, int> scale)
    {
        if (Layout.Geometry.ScrollRowAt(point.ToLayout(), client.ToLayout(), count, scale) is not { } row) return false;
        _firstRow = row;
        return true;
    }

    public void Paint(nint dc, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale,
        DesktopSelectionTheme? selectionTheme, string? insertBefore = null)
    {
        var viewport = client.ToLayout();
        var grid = Layout.Geometry.Measure(members.Count, viewport, scale);
        _firstRow = Math.Min(_firstRow, grid.LastFirstRow);
        int first = _firstRow * grid.Columns;
        int last = Math.Min(members.Count, first + grid.VisibleRows * grid.Columns);
        var (geometry, font) = Layout;
        nint previous = Win32.SelectObject(dc, font.DangerousGetHandle());
        try
        {
            Win32.SetBkMode(dc, 1);
            for (int index = first; index < last; index++)
            {
                string name = members[index];
                var cell = geometry.CellBounds(grid, index, _firstRow, scale).ToWin32();
                if (string.Equals(name, Selected, StringComparison.OrdinalIgnoreCase)) selectionTheme?.Draw(dc, in cell);

                PaintIcon(dc, cell, Layout, scale, name, findVisual(name));
                if (string.Equals(name, insertBefore, StringComparison.OrdinalIgnoreCase))
                    Fill(dc, new(cell.Left, cell.Top + scale(3), scale(2), cell.Height - scale(6)), 0xDC7829);
            }
            if (GroupGridLayout.ScrollThumb(grid, viewport, _firstRow, scale) is { } thumb)
                Fill(dc, thumb.ToWin32(), 0x929190);
        }
        finally { if (previous != 0) Win32.SelectObject(dc, previous); }
    }

    internal static void PaintIcon(nint dc, Win32.Rect cell, Metrics metrics, Func<int, int> scale,
        string name, DesktopItemVisual? visual)
    {
        int size = metrics.Geometry.IconSize;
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
