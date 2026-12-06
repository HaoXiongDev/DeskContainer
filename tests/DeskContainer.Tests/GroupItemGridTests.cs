using DeskContainer.App;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupItemGridTests
{
    [Theory]
    [InlineData(24, 96, 24)]
    [InlineData(48, 144, 72)]
    [InlineData(96, 192, 192)]
    public void GridFitsAndHitsItemsAtTheDesktopIconSize(int iconSizeDip, int dpi, int expectedPixels)
    {
        using var font = new DesktopIconFont((uint)dpi);
        var metrics = GroupItemGrid.Metrics.Create(iconSizeDip, (uint)dpi, font);
        var grid = new GroupItemGrid(_ => null, metrics);
        int Scale(int value) => (int)Math.Round(value * dpi / 96d);
        Win32.Rect viewport = new(0, 0, 900, 400);
        string[] members = ["first item", "second item"];

        Assert.Equal(expectedPixels, metrics.IconSize);
        Assert.True(metrics.CellWidth > expectedPixels);
        Assert.True(metrics.CellHeight > expectedPixels + 2 * font.LineHeight);

        var size = grid.Fit(members.Length, viewport, viewport, Scale);
        Win32.Rect fitted = new(0, 0, size.X, size.Y);
        Win32.Point second = new(Scale(4) + metrics.CellWidth + metrics.CellWidth / 2,
            Scale(GroupItemGrid.HeaderHeight + 4) + metrics.CellHeight - 1);
        Assert.Equal(members[1], grid.Hit(second, fitted, members, Scale));
    }
}
