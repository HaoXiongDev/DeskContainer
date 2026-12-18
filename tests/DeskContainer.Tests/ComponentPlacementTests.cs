using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class ComponentPlacementTests
{
    private static readonly LayoutRect Area = new(0, 0, 1200, 800);

    [Fact]
    public void LayoutRoundTripsAcrossDpiWithoutCreatingAGroup()
    {
        var monitor = new LayoutMonitor("left", new(-1500, 0, 1500, 1000), 120, false);
        var placement = ComponentPlacement.Store(new(-1400, 50, 375, 225), monitor);
        var copy = LayoutStore.Copy(new DesktopLayout { Weather = placement });
        Assert.Empty(copy.Groups);
        Assert.Equal(placement, copy.Weather);
        Assert.Equal(new LayoutRect(80, 40, 300, 180), placement.Restore(new("main", Area, 96, true)));
        Assert.Null(LayoutStore.Copy(new DesktopLayout()).Weather);
    }

    [Fact]
    public void OccupiedLocationUsesNearestFreeEdgeOrReturnsNoSlot()
    {
        LayoutRect desired = new(500, 100, 300, 180);
        LayoutRect group = new(760, 50, 400, 300);
        Assert.Equal(new LayoutRect(454, 100, 300, 180), ComponentPlacement.FindFree(desired, Area, [group], 6));
        Assert.Null(ComponentPlacement.FindFree(desired, Area, [Area], 6));
    }

    [Theory]
    [InlineData(6, 494)]
    [InlineData(0, 500)]
    public void FastResizeCannotCrossGroupEvenWithoutSnapping(int gap, int right)
    {
        LayoutRect start = new(20, 40, 300, 180);
        var result = ComponentPlacement.LimitResize(start, new(20, 40, 1000, 900), Area,
            [new(500, 50, 200, 350)], gap);
        Assert.Equal(right, result.Right);
        Assert.Equal(Area.Bottom, result.Bottom);
        Assert.Equal(start.Left, result.Left);
    }
}
