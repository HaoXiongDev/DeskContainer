using DeskContainer.App;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupSnapTests
{
    private static readonly DesktopMonitor Primary = new("primary", new(0, 0, 1000, 800), 96, true);

    [Fact]
    public void AdjacentGroupsKeepGapAndAlignTopEdges()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        Assert.Equal(new Win32.Rect(306, 100, 160, 140), snap.Apply(new(311, 105, 160, 140)));
    }

    [Fact]
    public void BothAxesCanSnapToDifferentNeighbors()
    {
        var snap = new GroupSnap([new(100, 115, 200, 180), new(90, 15, 400, 79)], [Primary], new());

        Assert.Equal(new Win32.Rect(306, 100, 160, 140), snap.Apply(new(311, 105, 160, 140)));
    }

    [Fact]
    public void NearestEdgeWinsAndRemainsSnappedUntilReleaseDistanceIsExceeded()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(492, 100, 170, 180)], [Primary], new());

        Assert.Equal(316, snap.Apply(new(314, 105, 170, 140)).Left);
        Assert.Equal(316, snap.Apply(new(307, 105, 170, 140)).Left);
        Assert.Equal(316, snap.Apply(new(332, 105, 170, 140)).Left);
        Assert.Equal(333, snap.Apply(new(333, 105, 170, 140)).Left);
    }

    [Fact]
    public void DestinationMonitorDpiScalesGapAndThreshold()
    {
        var secondary = new DesktopMonitor("secondary", new(1000, 0, 1000, 800), 144, false);
        var snap = new GroupSnap([new(1100, 100, 200, 180)], [Primary, secondary], new());

        Assert.Equal(new Win32.Rect(1309, 100, 160, 140), snap.Apply(new(1322, 105, 160, 140)));
    }

    [Fact]
    public void DistantAndOffscreenEdgesDoNotAttractTheWindow()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(600, 100, 192, 180)], [Primary], new());
        var distant = new Win32.Rect(309, 400, 160, 140);
        var nearScreenEdge = new Win32.Rect(793, 140, 205, 140);

        Assert.Equal(distant, snap.Apply(distant));
        Assert.Equal(nearScreenEdge, snap.Apply(nearScreenEdge));
    }
}
