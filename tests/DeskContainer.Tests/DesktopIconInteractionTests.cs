using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopIconInteractionTests
{
    [Fact]
    public void SpatialFocusAndRangeAnchorSurviveControlNavigationAndRename()
    {
        var selection = new DesktopSelection();
        selection.SetCells(
        [
            new("left", new(-100, 0, 40, 40)),
            new("below", new(-100, 50, 40, 40)),
            new("right", new(10, 0, 40, 40)),
        ]);
        selection.Point("left", false, false);
        selection.Navigate(1, 0, control: true, shift: false);
        Assert.Equal("right", selection.Focus);
        Assert.Equal("left", selection.Anchor);
        Assert.Equal(["left"], selection.Selected);

        selection.Point("right", false, true);
        Assert.Equal(["left", "below", "right"], selection.Selected);
        selection.Rename("right", "renamed");
        selection.SetCells([new("left", new(-100, 0, 40, 40)), new("renamed", new(10, 0, 40, 40))]);
        Assert.Equal("renamed", selection.Focus);
        Assert.Equal(["left", "renamed"], selection.Selected);
        selection.SetCells([new("left", new(-100, 0, 40, 40))]);
        Assert.Equal("left", selection.Focus);
    }

    [Fact]
    public void ContextTargetKeepsMultiselectionAndMarqueeUsesTheSameCellBounds()
    {
        var selection = new DesktopSelection();
        selection.SetCells([new("first", new(-50, 0, 40, 40)), new("second", new(0, 0, 40, 40))]);
        selection.Marquee(new(-12, 5, 14, 10), new HashSet<string>(), toggle: false);
        Assert.Equal("second", selection.Focus);
        Assert.Equal("second", selection.Anchor);
        selection.ContextTarget("second");
        Assert.Equal(["first", "second"], selection.Selected);
        Assert.Equal("second", selection.Focus);
        selection.Marquee(new(-50, 0, 40, 40), selection.Selected.ToHashSet(), toggle: true);
        Assert.Equal(["second"], selection.Selected);
        Assert.Equal("second", selection.Focus);
        selection.ToggleFocus();
        Assert.Empty(selection.Selected);
        Assert.Equal("second", selection.Focus);
    }

    [Fact]
    public void RangeSelectionKeepsSlightlyMisalignedIconsInTheSameColumn()
    {
        var selection = new DesktopSelection();
        selection.SetCells(
        [
            new("top", new(-101, 0, 40, 40)),
            new("middle", new(-98, 50, 40, 40)),
            new("bottom", new(-102, 100, 40, 40)),
            new("right", new(-30, 0, 40, 40)),
        ]);
        selection.Point("top", false, false);
        selection.Point("right", false, true);
        Assert.Equal(["top", "middle", "bottom", "right"], selection.Selected);
    }

    [Theory]
    [InlineData(120u, 60, 93, 122)]
    [InlineData(144u, 72, 112, 146)]
    public void DesktopGridScalesNominalIconAndSpacingOnce(uint dpi, int size, int width, int height)
    {
        // Explorer reports a nominal 48-DIP icon and 93x122 physical spacing at 120 DPI.
        var geometry = LooseIconGrid.Measure(48, 93 * 96d / 120, 122 * 96d / 120, dpi, 19);
        Assert.Equal(new GroupGridLayout(size, width, height), geometry);
    }

    [Fact]
    public void GridReusesFreedCellAndDoesNotOverlapAvailableNeighbor()
    {
        var area = new LayoutRect(-120, 10, 120, 80);
        var origin = new LayoutRect(-120, 10, 40, 40);
        var neighbor = new LayoutRect(-120, 50, 40, 40);
        Assert.Equal(neighbor, LooseIconGrid.FindSpace(area, origin, [origin], align: true));
        Assert.Equal(origin, LooseIconGrid.FindSpace(area, origin, [neighbor], align: true));
        Assert.Null(LooseIconGrid.FindSpace(origin, origin, [origin], align: false));
    }

    [Fact]
    public void OldSettingsDefaultToGroupsAndTitleChangesPreserveTakeover()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, "{}");
        var original = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.False(original.TakeOverDesktopIcons);

        Guid groupId = Guid.NewGuid();
        AppSettingsStore.Update(path, current => current.WithDesktopTakeover(true).WithGroupTitle(groupId, "existing tab"));
        var reloaded = AppSettingsStore.LoadOrCreate(workspace.Root, out notice);
        Assert.Null(notice);
        Assert.True(reloaded.TakeOverDesktopIcons);
        Assert.Equal("existing tab", reloaded.Groups[groupId].Title);
    }
}
