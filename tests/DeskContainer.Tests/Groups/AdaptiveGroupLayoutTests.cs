using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class AdaptiveGroupLayoutTests
{
    private static readonly LayoutMonitor Original = new("main", new(0, 0, 2560, 1380), 120, true);

    private static DesktopGroup Group(double x, double y, double width, double height) =>
        new() { X = x, Y = y, Width = width, Height = height, MonitorId = "main" };

    private static LayoutRect[] Arrange(DesktopGroup[] groups, LayoutMonitor target, LayoutMonitor? reference = null)
    {
        var minimum = new GridPoint(LayoutScale.ToPixels(140, target.Dpi), LayoutScale.ToPixels(140, target.Dpi));
        var inputs = groups.Select(g => new GroupPlacementInput(g, reference ?? Original, minimum)).ToArray();
        var bounds = AdaptiveGroupLayout.Arrange(inputs, target, true, 6);
        return groups.Select(g => bounds[g.Id]).ToArray();
    }

    [Theory]
    [InlineData(1920, 1032, 96)]
    [InlineData(1600, 852, 96)]
    [InlineData(1366, 720, 96)]
    [InlineData(1280, 672, 96)]
    [InlineData(1920, 1008, 144)]
    [InlineData(3840, 2080, 192)]
    public void RightColumnAndBottomRowShareOneCornerAndRestoreExactly(int width, int height, int dpi)
    {
        DesktopGroup[] groups =
        [
            Group(1560.8, 207.2, 472.8, 328.8), Group(1560.8, 542.4, 472.8, 232.8),
            Group(1560.8, 781.6, 472.8, 163.2), Group(1560.8, 951.2, 472.8, 142.4),
            Group(510.4, 952, 1044, 142.4), Group(257.6, 952, 246.4, 142.4)
        ];
        var saved = LayoutStore.SerializeBytes(new DesktopLayout { Groups = [.. groups] });
        var expected = groups.Select(g => GroupPlacement.RestoreBounds(g, Original, default, true)).ToArray();
        var target = new LayoutMonitor("main", new(-width, 40, width, height), (uint)dpi, true);
        var fitted = Arrange(groups, target);
        for (int i = 0; i < fitted.Length; i++)
        {
            var rect = fitted[i];
            Assert.InRange(rect.Left, -width, -rect.Width);
            Assert.InRange(rect.Top, 40, 40 + height - rect.Height);
            Assert.True(rect.Width >= LayoutScale.ToPixels(140, target.Dpi));
            Assert.True(rect.Height >= LayoutScale.ToPixels(140, target.Dpi));
            Assert.DoesNotContain(fitted.Take(i), rect.Overlaps);
            if (i < 3)
            {
                Assert.Equal(fitted[3].Right, rect.Right);
                Assert.InRange(fitted[i + 1].Top - rect.Bottom, 0, LayoutScale.ToPixels(8, target.Dpi));
            }
            if (i > 3)
            {
                Assert.InRange(fitted[i - 1].Left - rect.Right, 0, LayoutScale.ToPixels(8, target.Dpi));
                Assert.InRange(Math.Abs(fitted[3].Bottom - rect.Bottom), 0, 2);
            }
        }
        Assert.Equal(expected, Arrange(groups, Original));
        Assert.Equal(fitted, Arrange(groups, target));
        Assert.Equal(saved, LayoutStore.SerializeBytes(new DesktopLayout { Groups = [.. groups] }));
    }

    [Fact]
    public void AdjacentWindowsUseEmptySpaceBeforeShrinkingAndKeepEdgeMargins()
    {
        var target = new LayoutMonitor("main", new(20, 40, 1000, 640), 96, true);
        var bounds = Arrange([Group(1434, 896, 300, 200), Group(1740, 896, 300, 200)], target);
        Assert.Equal(new LayoutRect(406, 472, 300, 200), bounds[0]);
        Assert.Equal(new LayoutRect(712, 472, 300, 200), bounds[1]);
    }

    [Fact]
    public void IndependentWindowsAvoidEachOtherWhileIntentionalOverlapSurvives()
    {
        var target = new LayoutMonitor("main", new(0, 0, 800, 600), 96, true);
        var bounds = Arrange([Group(100, 200, 380, 220), Group(140, 240, 380, 220),
            Group(700, 200, 380, 220)], target);
        Assert.True(bounds[0].Overlaps(bounds[1]));
        Assert.False(bounds[2].Overlaps(bounds[0]));
        Assert.False(bounds[2].Overlaps(bounds[1]));
    }

    [Fact]
    public void CollapsedWindowReservesOnlyItsHeaderAndKeepsItsExpandedHeight()
    {
        var first = Group(1740, 848, 300, 360);
        first.IsCollapsed = true;
        var bounds = Arrange([first, Group(1740, 894, 300, 200)],
            new("main", new(0, 0, 800, 420), 96, true));
        Assert.Equal(360, bounds[0].Height);
        Assert.Equal(46, bounds[1].Top - bounds[0].Top);
        Assert.Equal(200, bounds[1].Height);
    }

    [Theory]
    [InlineData(1600, 852)]
    [InlineData(1920, 1032)]
    public void StartingOnSmallerWorkAreaDoesNotMistakeClippingForIntentionalOverlap(int width, int height)
    {
        var small = new LayoutMonitor("main", new(0, 0, width, height), 96, true);
        DesktopGroup[] groups = [Group(1560, 542, 472, 232), Group(1560, 781, 472, 163), Group(1560, 951, 472, 142)];
        var fitted = Arrange(groups, small, small);
        Assert.Equal(7, fitted[1].Top - fitted[0].Bottom);
        Assert.Equal(7, fitted[2].Top - fitted[1].Bottom);
        Assert.Equal(height, fitted[2].Bottom);
        Assert.Equal(groups.Select(g => GroupPlacement.RestoreBounds(g, Original, default)), Arrange(groups, Original, small));
    }

    [Fact]
    public void UpwardExpansionRestoresTheTitleAnchorAfterAnIntermediateChange()
    {
        var group = Group(1700, 1050, 300, 240);
        var small = Original with { WorkArea = new(0, 0, 1280, 720) };
        var fitted = Assert.Single(Arrange([group], small));
        Assert.True(fitted.Bottom <= small.WorkArea.Bottom);
        Assert.Equal(GroupPlacement.RestoreBounds(group, Original, default, true), Assert.Single(Arrange([group], Original)));
    }

    [Fact]
    public void WindowsWrapWhenEvenMinimumWidthsCannotFitOnOneRow()
    {
        var target = new LayoutMonitor("main", new(0, 0, 300, 300), 96, true);
        var groups = Enumerable.Range(0, 4).Select(i => Group(10 + i * 306, 30, 300, 300)).ToArray();
        var bounds = Arrange(groups, target);
        for (int i = 0; i < bounds.Length; i++)
        {
            Assert.DoesNotContain(bounds.Take(i), bounds[i].Overlaps);
            Assert.True(bounds[i].Width >= 140 && bounds[i].Height >= 140);
        }
    }

    [Fact]
    public void SeparateWindowsCanShareLimitedWidth()
    {
        var target = new LayoutMonitor("main", new(0, 0, 800, 400), 96, true);
        var bounds = Arrange([Group(8, 8, 700, 380), Group(1340, 8, 700, 380)], target);
        Assert.False(bounds[0].Overlaps(bounds[1]));
        Assert.All(bounds, rect => Assert.InRange(rect.Width, 140, 660));
    }
}
