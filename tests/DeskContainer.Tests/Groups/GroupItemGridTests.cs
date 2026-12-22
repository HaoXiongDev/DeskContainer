using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupItemGridTests
{
    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    public void SingleColumnStaysCenteredWithOrWithoutScrolling(int dpi)
    {
        int Scale(int value) => LayoutScale.ToPixels(value, (uint)dpi);
        var layout = new GroupGridLayout(Scale(48), Scale(76), Scale(88));
        var client = new LayoutRect(0, 0, Scale(140), Scale(320));
        var fit = layout.Viewport(3, client, 0, Scale);
        var scrolling = layout.Viewport(6, client, Scale(30), Scale);
        Assert.Null(fit.Thumb(Scale));
        Assert.NotNull(scrolling.Thumb(Scale));
        var cell = fit.CellBounds(0);
        var icon = GroupItemGrid.IconBounds(cell.ToWin32(), layout.IconSize, Scale);
        Assert.InRange(Math.Abs(icon.Left - (client.Width - icon.Right)), 0, 1);
        Assert.Equal(cell.Left, scrolling.CellBounds(1).Left);
        Assert.Equal(-1, fit.Hit(new(cell.Left - 1, cell.Top)));
        Assert.Equal(0, fit.Hit(new(cell.Right - 1, cell.Top)));
        Assert.Equal(-1, fit.Hit(new(cell.Right, cell.Top)));
        Assert.Equal(1, scrolling.Hit(scrolling.CellBounds(1).Center));
        Assert.Equal(cell, layout.CellBounds(fit.Grid, 0, 0, Scale));
        Assert.Equal(-1, layout.Hit(new(cell.Left - 1, cell.Top), client, 3, 0, Scale));
    }

    [Theory]
    [InlineData(167, 5, 2)]
    [InlineData(220, 5, 2)]
    [InlineData(400, 1, 1)]
    [InlineData(400, 3, 3)]
    [InlineData(400, 7, 5)]
    public void MultiColumnWindowsAlwaysStartAtLeftPadding(int width, int count, int columns)
    {
        var layout = new GroupGridLayout(48, 76, 96);
        var client = new Win32.Rect(0, 0, width, 400);
        var viewport = layout.Viewport(count, client.ToLayout(), 0, x => x);
        var first = viewport.CellBounds(0);
        var last = viewport.CellBounds(columns - 1);
        Assert.Equal(4, first.Left);
        Assert.Equal(4, layout.Viewport(1, client.ToLayout(), 0, x => x).CellBounds(0).Left);
        Assert.True(last.Right <= viewport.Clip.Right);
        if (count > columns) Assert.Equal(first.Left, viewport.CellBounds(columns).Left);
        var grid = new GroupItemGrid(_ => null, new(layout, new DesktopIconFont(96)));
        string[] names = Enumerable.Range(0, count).Select(i => $"item{i}").ToArray();
        for (int i = 0; i < count; i++)
        {
            var cell = viewport.CellBounds(i);
            Assert.Equal(first.Left + i % columns * 76, cell.Left);
            Assert.Equal(names[i], grid.DropAt(cell.Center.ToWin32(), client, names, x => x).Before);
        }
    }

    [Fact]
    public void NarrowColumnFitsAndRestoresAcrossDisplayProfiles()
    {
        using var workspace = new TestWorkspace();
        var layout = new GroupGridLayout(48, 76, 88);
        var main = new LayoutMonitor("main", new(0, 0, 1920, 1080), 96, true);
        var group = new DesktopGroup { MonitorId = main.Id };
        var model = new DesktopLayout { Groups = [group] };
        var minimum = layout.MinimumSize(3, x => x);
        Assert.Equal(96, minimum.X);
        Assert.Equal(96, layout.Fit(3, new(0, 0, 140, 320), main.WorkArea, x => x).X);
        Assert.Equal(45, layout.Viewport(3, new(0, 0, 166, 320), 0, x => x).CellBounds(0).Left);
        Assert.Equal(4, layout.Viewport(3, new(0, 0, 167, 320), 0, x => x).CellBounds(0).Left);
        DisplayLayoutMemory.Activate(model, [main], (_, _) => minimum, true, 6);
        workspace.LayoutStore.Save(model);
        Assert.Equal(4, workspace.LayoutStore.Load().SchemaVersion);
        GroupPlacement.StoreBounds(group, new(30, 40, 96, 320), [main]);
        DisplayLayoutMemory.Activate(model, [main with { Dpi = 120 }], (_, _) => minimum, true, 6);
        group.Width = 300;
        workspace.LayoutStore.Save(model);
        var restored = workspace.LayoutStore.Load();
        Assert.Equal(5, restored.SchemaVersion);
        DisplayLayoutMemory.Activate(restored, [main], (_, _) => minimum, true, 6);
        Assert.Equal(96, Assert.Single(restored.Groups).Width);
    }

    [Theory]
    [InlineData(0, 3, 2, 0, 1, 3)]
    [InlineData(3, 1, 0, 2, 3, 1)]
    [InlineData(1, 4, 0, 3, 1, 2)]
    [InlineData(1, 1, 0, 1, 2, 3)]
    [InlineData(-1, 2, 0, 1, 2, 3)]
    public void PreviewOnlyShiftsNeighborsBetweenSourceAndInsertion(int source, int before, params int[] expected)
    {
        for (int index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index], GroupWindow.PreviewIndex(index, source, before));
    }

    [Fact]
    public void JoinHintRequiresAtLeastOneNewItemInTheTargetGroup()
    {
        string[] members = ["first", "second"];
        Assert.False(GroupWindow.AddsItems(members, ["first"]));
        Assert.False(GroupWindow.AddsItems(members, ["SECOND", "first"]));
        Assert.True(GroupWindow.AddsItems(members, ["first", "third"]));
        Assert.True(GroupWindow.AddsItems(Array.Empty<string>(), ["first"]));
    }

    [Theory]
    [InlineData(24, 96, 24)]
    [InlineData(48, 144, 72)]
    [InlineData(96, 192, 192)]
    public void GridFitsAndHitsItemsAtTheDesktopIconSize(int iconSizeDip, int dpi, int expectedPixels)
    {
        var font = new DesktopIconFont((uint)dpi);
        var metrics = GroupItemGrid.Metrics.Create(iconSizeDip, (uint)dpi, font);
        var grid = new GroupItemGrid(_ => null, metrics);
        int Scale(int value) => (int)Math.Round(value * dpi / 96d);
        Win32.Rect viewport = new(0, 0, 900, 400);
        string[] members = ["first item", "second item"];

        Assert.Equal(expectedPixels, metrics.Geometry.IconSize);
        Assert.True(metrics.Geometry.CellWidth > expectedPixels);
        Assert.True(metrics.Geometry.CellHeight > expectedPixels + 2 * font.LineHeight);

        var size = grid.Fit(members.Length, viewport, viewport, Scale);
        Win32.Rect fitted = new(0, 0, size.X, size.Y);
        Win32.Point second = new(Scale(4) + metrics.Geometry.CellWidth + metrics.Geometry.CellWidth / 2,
            Scale(GroupGridLayout.HeaderHeight + 4) + metrics.Geometry.CellHeight - 1);
        Assert.Equal(members[1], grid.Hit(second, fitted, members, Scale));
    }

    [Fact]
    public void PartialRowsShareTheSameClipForDrawingAndInput()
    {
        var layout = new GroupGridLayout(48, 76, 96);
        var client = new LayoutRect(0, 0, 167, 48 + 96 + 30);
        var top = layout.Viewport(5, client, 0, x => x);
        Assert.Equal(4, top.EndIndex);
        Assert.Equal(30, top.Clip.Bottom - top.CellBounds(2).Top);
        Assert.Equal(2, top.Hit(new(10, top.Clip.Bottom - 1)));
        Assert.Equal(-1, top.Hit(new(10, top.Clip.Bottom)));
        Assert.Equal(-1, top.Hit(new(10, top.Clip.Top - 1)));
        Assert.Equal(-1, top.Hit(new(top.Clip.Right, top.Clip.Top)));

        var middle = layout.Viewport(5, client, 80, x => x);
        Assert.Equal(0, middle.FirstIndex);
        Assert.Equal(5, middle.EndIndex);
        Assert.Equal(0, middle.Hit(new(8, middle.Clip.Top)));
        Assert.Equal(4, middle.Hit(new(8, middle.Clip.Bottom - 1)));
        Assert.Equal(-1, middle.Hit(new(100, middle.Clip.Bottom - 1)));
        var end = layout.Viewport(5, client, int.MaxValue, x => x);
        Assert.Equal(2, end.FirstIndex);
        Assert.Equal(end.Clip.Bottom, end.CellBounds(4).Bottom);
        Assert.Equal(end.Clip.Bottom, end.Thumb(x => x)?.Bottom);
        Assert.Equal(end.MaxOffset, end.ScrollOffsetAt(new(end.Clip.Right, end.Clip.Bottom - 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(95)]
    public void ScrollRangeEqualsOnlyTheOverflow(int overflow)
    {
        var layout = new GroupGridLayout(48, 76, 96);
        var viewport = layout.Viewport(4, new(0, 0, 167, 48 + 192 - overflow), 0, x => x);
        Assert.Equal(overflow, viewport.MaxOffset);
        Assert.Equal(4, viewport.EndIndex);
        Assert.Equal(overflow == 0, viewport.Thumb(x => x) is null);
        Assert.Equal(overflow > 0 ? 1f : 0f, GroupItemGrid.EdgeFade(overflow, viewport.MaxOffset));
        Assert.Equal(0f, GroupItemGrid.EdgeFade(0, viewport.MaxOffset));
    }

    [Fact]
    public void WheelUsesDisplayedPixelsAndReversesWithoutJumping()
    {
        var grid = new GroupItemGrid(_ => null, new(new(48, 76, 96), new DesktopIconFont(96)));
        Win32.Rect client = new(0, 0, 167, 168);
        string[] items = ["a", "b", "c", "d", "e"];
        grid.Scroll(-30, client, items.Length, x => x);
        Assert.Equal(0, grid.Offset);
        Assert.True(grid.AdvanceScroll(0.016f));
        Assert.InRange(grid.Offset, 1, 11);
        int edge = 44 + 96 - grid.Offset;
        Assert.Equal("a", grid.Hit(new(10, edge - 1), client, items, x => x));
        Assert.Equal("c", grid.Hit(new(10, edge), client, items, x => x));
        Assert.Equal(edge, grid.CellAt(new(10, edge), client, items.Length, x => x).Top);
        int current = grid.Offset;
        grid.Scroll(30, client, items.Length, x => x);
        Assert.Equal(current, grid.Offset);
        grid.AdvanceScroll(0.016f);
        Assert.True(grid.Offset < current);
        grid.AdvanceScroll(1);
        Assert.Equal(0, grid.Offset);
        Assert.False(grid.IsScrolling);
    }
}
