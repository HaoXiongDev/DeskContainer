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

    [Fact]
    public void GlowRetainsOverlapAndIdentifiesSnappedEdges()
    {
        var snap = new GroupSnap([new(100, 115, 200, 180), new(90, 15, 400, 79)], [Primary], new());
        var approaching = snap.GetGlow(snap.Apply(new(319, 113, 160, 140)));
        var snapped = snap.GetGlow(snap.Apply(new(311, 105, 160, 140)));

        Assert.InRange(approaching.Horizontal!.Value.Edge.Intensity, 1, 99);
        Assert.False(approaching.Horizontal!.Value.Edge.Snapped);
        Assert.Equal(new SnapGlow(0, new EdgeGlow(GlowSide.Left, 115, 240, 100, Snapped: true)), snapped.Horizontal);
        Assert.Equal(new SnapGlow(1, new EdgeGlow(GlowSide.Top, 306, 466, 100, Snapped: true)), snapped.Vertical);
        Assert.Equal(GlowSide.Right, snapped.Horizontal!.Value.Edge.Opposite.Side);
    }

    [Fact]
    public void GlowCanBeDisabledWithoutDisablingSnapping()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new() { GlowEnabled = false });

        var bounds = snap.Apply(new(311, 105, 160, 140));
        Assert.Equal(306, bounds.Left);
        Assert.Equal(default, snap.GetGlow(bounds));
    }

    [Fact]
    public void ResizingLeftEdgeAlignsStackedGroupsAndHoldsUntilReleaseDistance()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        var aligned = Apply(108);
        Assert.Equal(new Win32.Rect(100, 286, 200, 140), aligned);
        Assert.Equal(new SnapGlow(0, new EdgeGlow(GlowSide.Top, 100, 300, 100, Snapped: true)),
            snap.GetGlow(aligned).Vertical);
        Assert.Equal(100, Apply(116).Left);
        Assert.Equal(117, Apply(117).Left);
        Assert.Equal(111, Apply(111).Left);
        Assert.Equal(100, Apply(109).Left);

        Win32.Rect Apply(int left) => snap.ApplyResize(new(left, 286, 300 - left, 140), GlowSide.Left, null, 140, 100);
    }

    [Fact]
    public void ResizingBottomEdgeAlignsGroupsSideBySide()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        Assert.Equal(new Win32.Rect(306, 100, 160, 180),
            snap.ApplyResize(new(306, 100, 160, 173), null, GlowSide.Bottom, 140, 100));
    }

    [Fact]
    public void CornerResizeCanAlignWithDifferentNeighborsOnBothAxes()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(306, 0, 200, 94)], [Primary], new());

        Assert.Equal(new Win32.Rect(306, 100, 194, 160),
            snap.ApplyResize(new(312, 106, 188, 154), GlowSide.Left, GlowSide.Top, 140, 100));
    }

    [Fact]
    public void ResizingDoesNotAlignWithDistantGroupsOrShrinkBelowMinimumSize()
    {
        var snap = new GroupSnap([new(100, 100, 130, 180)], [Primary], new());
        var tooNarrow = new Win32.Rect(90, 286, 140, 140);
        var distant = new Win32.Rect(108, 350, 160, 140);

        Assert.Equal(tooNarrow, snap.ApplyResize(tooNarrow, GlowSide.Left, null, 140, 100));
        Assert.Equal(distant, snap.ApplyResize(distant, GlowSide.Left, null, 140, 100));
    }

    [Fact]
    public void ResizeAlignmentUsesMonitorDpiAndHonorsDisabledSnapping()
    {
        var secondary = new DesktopMonitor("secondary", new(1000, 0, 1000, 800), 144, false);
        var raw = new Win32.Rect(1114, 289, 236, 140);
        var snap = new GroupSnap([new(1100, 100, 250, 180)], [Primary, secondary], new());
        var disabled = new GroupSnap([new(1100, 100, 250, 180)], [Primary, secondary], new() { Enabled = false });

        Assert.Equal(1100, snap.ApplyResize(raw, GlowSide.Left, null, 140, 100).Left);
        Assert.Equal(raw, disabled.ApplyResize(raw, GlowSide.Left, null, 140, 100));
    }

    [Fact]
    public void RepeatedClearDoesNotRestartTheFade()
    {
        var fade = new EdgeGlowFade();
        var edge = new EdgeGlow(GlowSide.Left, 100, 240, 100);
        Assert.True(fade.Set(edge, 10));
        Assert.True(fade.Set(null, 20));
        Assert.False(fade.Set(null, 60));
        Assert.Equal(edge with { Intensity = 50 }, fade.Sample(90));
        Assert.Null(fade.Sample(160));
        Assert.False(fade.IsFading);
    }

    [Fact]
    public void SnappedEdgePulsesOnceAndReleaseFadesFromItsCurrentBrightness()
    {
        var fade = new EdgeGlowFade();
        var edge = new EdgeGlow(GlowSide.Left, 100, 240, 100, Snapped: true);
        fade.Set(edge, 100);
        Assert.Equal(100, fade.Sample(195)?.Intensity);
        fade.Set(edge with { End = 230 }, 200);
        Assert.Equal(62, fade.Sample(400)?.Intensity);
        Assert.False(fade.NeedsFrames(400));

        fade.Set(null, 410);
        Assert.Equal(31, fade.Sample(480)?.Intensity);
        Assert.Null(fade.Sample(550));
    }
}
