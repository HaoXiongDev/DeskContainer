using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Paint and hit testing use the same client rectangles, independent of screen position.
internal sealed class GroupItemGrid(Func<string, DesktopItemVisual?> findVisual, GroupItemGrid.Metrics metrics)
{
    private int _firstRow;
    private readonly DesktopSelectionTheme _selectionTheme = new();
    public string? Selected { get; private set; }
    public Metrics Layout { get; set; } = metrics;

    internal readonly record struct Metrics(GroupGridLayout Geometry, DesktopIconFont Font)
    {
        public static Metrics Create(double sizeDip, uint dpi, DesktopIconFont font) =>
            new(GroupGridLayout.Create(sizeDip, dpi, font.LineHeight), font);
    }

    public void Select(string? name) => Selected = name;
    public void UpdateSelectionTheme() => _selectionTheme.Invalidate();

    public void Reset() => _firstRow = 0;

    public Win32.Point Fit(int count, Win32.Rect client, Win32.Rect workArea, Func<int, int> scale) =>
        Layout.Geometry.Fit(count, client.ToLayout(), workArea.ToLayout(), scale).ToWin32();

    public string? Hit(Win32.Point point, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale)
    {
        int index = Layout.Geometry.Hit(point.ToLayout(), client.ToLayout(), members.Count, _firstRow, scale);
        return index < 0 ? null : members[index];
    }

    public Win32.Rect CellAt(Win32.Point point, Win32.Rect client, int count, Func<int, int> scale)
    {
        var viewport = client.ToLayout();
        var grid = Layout.Geometry.Measure(count, viewport, scale);
        int index = Layout.Geometry.Hit(point.ToLayout(), viewport, count, _firstRow, scale);
        return Layout.Geometry.CellBounds(grid, index, _firstRow, scale).ToWin32();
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

    public void Paint(CompositionInk ink, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale,
        int header, string? insertBefore, uint dpi,
        Func<string, (float Scale, float OffsetY, float Opacity, uint Highlight)>? itemAnimator = null)
    {
        var viewport = client.ToLayout();
        var grid = Layout.Geometry.Measure(members.Count, viewport, scale);
        _firstRow = Math.Min(_firstRow, grid.LastFirstRow);
        int first = _firstRow * grid.Columns;
        int last = Math.Min(members.Count, first + grid.VisibleRows * grid.Columns);
        for (int index = first; index < last; index++)
        {
            string name = members[index];
            var cell = Layout.Geometry.CellBounds(grid, index, _firstRow, scale).ToWin32();
            cell.Top -= header;
            cell.Bottom -= header;
            var anim = itemAnimator?.Invoke(name);
            if (anim is { OffsetY: not 0 } a)
            {
                int dy = (int)MathF.Round(a.OffsetY);
                cell = new(cell.Left, cell.Top + dy, cell.Width, cell.Height);
            }
            bool selected = string.Equals(name, Selected, StringComparison.OrdinalIgnoreCase);
            PaintIcon(ink, cell, Layout, scale, name, findVisual(name),
                opacity: anim?.Opacity ?? 1f,
                highlight: anim?.Highlight ?? 0u,
                selection: selected ? (_selectionTheme, dpi) : null,
                iconScale: anim?.Scale ?? 1f);
            if (string.Equals(name, insertBefore, StringComparison.OrdinalIgnoreCase))
                ink.Fill(new(cell.Left, cell.Top + scale(3), scale(2), cell.Height - scale(6)), 0xFF2978DC);
        }
        if (GroupGridLayout.ScrollThumb(grid, viewport, _firstRow, scale) is { } thumb)
            ink.Fill(new(thumb.Left, thumb.Top - header, thumb.Width, thumb.Height), 0xFF909192, scale(1));
    }

    internal const int CaptionSidePaddingDip = 3;

    internal readonly record struct IconHitArea(LayoutRect Icon, LayoutRect Caption)
    {
        public bool Contains(GridPoint point) => Icon.Contains(point) || Caption.Contains(point);
    }

    internal static IconHitArea PaintIcon(CompositionInk ink, Win32.Rect cell, Metrics metrics, Func<int, int> scale,
        string name, DesktopItemVisual? visual, float opacity = 1, int labelLines = 2, uint highlight = 0,
        bool measureHitArea = false, (DesktopSelectionTheme Theme, uint Dpi)? selection = null, float iconScale = 1f)
    {
        int size = metrics.Geometry.IconSize;
        string label = visual?.DisplayName ?? Path.GetFileName(name);
        var text = new Win32.Rect(cell.Left + scale(CaptionSidePaddingDip), cell.Top + size + scale(4), cell.Width - scale(2 * CaptionSidePaddingDip),
            labelLines * metrics.Font.LineHeight);
        var caption = measureHitArea || selection is not null ? ink.MeasureIconCaption(label, text, metrics.Font) : default;
        uint foreground = 0xFFFFFFFF;
        if (selection is { } native)
        {
            int bottom = Math.Min(cell.Bottom, text.Top + caption.Height + scale(3));
            foreground = native.Theme.Draw(ink, new(cell.Left, cell.Top, cell.Width, bottom - cell.Top), native.Dpi);
        }
        if (highlight != 0)
        {
            int labelHeight = ink.MeasureWrappedTextHeight(label, text, metrics.Font);
            int bottom = Math.Min(cell.Bottom, text.Top + labelHeight + scale(3));
            ink.Fill(new(cell.Left, cell.Top, cell.Width, bottom - cell.Top), highlight, scale(3));
        }
        var icon = IconBounds(cell, size, scale);
        if (MathF.Abs(iconScale - 1f) > 0.01f)
        {
            int scaledSize = Math.Max(1, (int)MathF.Round(icon.Width * iconScale));
            icon = new(icon.Left + (icon.Width - scaledSize) / 2, icon.Top + (icon.Height - scaledSize) / 2, scaledSize, scaledSize);
        }
        if (visual is not null)
            ink.DrawIcon(visual, icon, opacity);
        else
            ink.DrawText("·", new(cell.Left, cell.Top, cell.Width, size), scale(12), 400, 0xFFFFFFFF, centered: true);
        uint textColor = opacity < 0.99f
            ? (uint)Math.Clamp((int)MathF.Round(opacity * 255f), 0, 255) << 24 | (foreground & 0x00FFFFFF)
            : foreground;
        ink.DrawText(label, text, metrics.Font.PixelSize, metrics.Font.Weight, textColor,
            centered: true, wrap: true, shadow: scale(1), family: metrics.Font.Family, lineHeight: metrics.Font.LineHeight);
        return measureHitArea ? new(icon.ToLayout(), caption.ToLayout()) : default;
    }

    public static Win32.Rect IconBounds(Win32.Rect cell, int size, Func<int, int> scale) =>
        new(cell.Left + (cell.Width - size) / 2, cell.Top + scale(2), size, size);
}
