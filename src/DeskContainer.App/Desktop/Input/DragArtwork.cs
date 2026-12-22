using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal readonly record struct DragArtwork(string Name, DesktopItemVisual? Visual, Win32.Rect Cell,
    Win32.Rect Icon, DesktopIconFont Font, uint Dpi, GroupItemGrid.IconLayoutStyle Style, int Lines)
{
    private int Shadow => LayoutScale.ToPixels(1, Dpi);
    private Win32.Rect Caption => new(Cell.Left + Style.CaptionSidePadding,
        Icon.Bottom + Style.CaptionOffset - Style.TopOffset,
        Math.Max(1, Cell.Width - 2 * Style.CaptionSidePadding), Lines * Font.LineHeight);

    internal static Win32.Rect Bounds(IReadOnlyList<DragArtwork> items)
    {
        int left = items.Min(item => item.Cell.Left);
        int top = items.Min(item => item.Icon.Top);
        return new(left, top, items.Max(item => item.Cell.Right) - left,
            items.Max(item => item.Caption.Bottom + item.Shadow) - top);
    }

    internal void Paint(CompositionInk ink, Win32.Point origin)
    {
        Win32.Rect Relative(Win32.Rect rect) =>
            new(rect.Left - origin.X, rect.Top - origin.Y, rect.Width, rect.Height);

        if (Visual is { } visual) ink.DrawIcon(visual, Relative(Icon));
        ink.DrawText(Visual?.DisplayName ?? Path.GetFileName(Name), Relative(Caption), Font.PixelSize, Font.Weight,
            0xFFFFFFFF, centered: true, wrap: true, shadow: Shadow, family: Font.Family, lineHeight: Font.LineHeight);
    }
}
