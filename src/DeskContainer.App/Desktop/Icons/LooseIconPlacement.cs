using DeskContainer.Core;

namespace DeskContainer.App;

internal readonly record struct LooseIconPlacement(uint Dpi, int IconSize, int LineHeight)
{
    internal LayoutRect OccupiedBounds(LayoutRect cell)
    {
        // Match the two-line desktop artwork and leave room for the caption shadow.
        int inset = Math.Min(LayoutScale.ToPixels(GroupItemGrid.CaptionSidePaddingDip - 1, Dpi),
            Math.Max(0, (cell.Width - IconSize) / 2));
        int height = Math.Min(cell.Height, IconSize + GroupItemGrid.IconLayoutStyle.Desktop.CaptionOffset + 1 + 2 * LineHeight);
        return new(cell.Left + inset, cell.Top, cell.Width - 2 * inset, height);
    }

    internal LayoutRect? FindSpace(LayoutRect area, LayoutRect preferred, List<LayoutRect> occupied)
    {
        var footprint = OccupiedBounds(preferred);
        int leftPadding = footprint.Left - preferred.Left;
        // Search in artwork coordinates while keeping the full icon cell inside the work area.
        var searchArea = new LayoutRect(area.Left + leftPadding, area.Top,
            area.Width - (preferred.Width - footprint.Width), area.Height - (preferred.Height - footprint.Height));
        var result = LooseIconGrid.FindSpace(searchArea, footprint, occupied, align: false);
        return result is { } fit ? new LayoutRect(fit.Left - leftPadding, fit.Top, preferred.Width, preferred.Height) : null;
    }
}
