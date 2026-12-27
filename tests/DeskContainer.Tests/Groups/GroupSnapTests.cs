using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupSnapTests
{
    private static readonly LayoutMonitor Primary = new("primary", new(0, 0, 1000, 800), 96, true);

    [Fact]
    public void LeftResizeKeepsCanvasStationaryAtSnappedRightEdge()
    {
        var reserve = new Win32.Rect(-4, 214, 1480, 232);
        var canvas = reserve;
        foreach (int width in new[] { 504, 328, 482, 350, 397 })
        {
            var card = new Win32.Rect(1476 - width, 214, width, 232);
            canvas = GroupWindow.ReserveResizeCanvas(canvas, card);
            Assert.Equal(reserve, canvas);
            Assert.Equal(canvas.Width, card.Left - canvas.Left + card.Width);
        }
    }

    [Fact]
    public void RightResizeTracksCardWidthWithoutExtraCanvas()
    {
        var canvas = new Win32.Rect(1079, 214, 397, 232);
        foreach (int width in new[] { 504, 328, 482, 350, 397 })
        {
            var card = new Win32.Rect(1079, 214, width, 232);
            canvas = GroupWindow.ReserveResizeCanvas(canvas, card);
            Assert.Equal(card, canvas);
        }
    }

    [Fact]
    public void FastBottomResizeKeepsCanvasStableWhenReversingAboveNeighbor()
    {
        var initial = new Win32.Rect(1312, 672, 540, 320);
        var canvas = initial;
        foreach (int height in new[] { 290, 190, 276, 320, 230, 319 })
        {
            canvas = GroupWindow.ReserveResizeCanvas(canvas, new(1312, 672, 540, height));
            Assert.Equal(initial, canvas);
        }

        var grown = GroupWindow.ReserveResizeCanvas(canvas, new(1312, 672, 540, 330));
        Assert.Equal(initial.Top, grown.Top);
        Assert.Equal(initial.Width, grown.Width);
        Assert.Equal(1002, grown.Bottom);
        Assert.Equal(grown, GroupWindow.ReserveResizeCanvas(grown, initial));
    }

    [Fact]
    public void AdjacentGroupsKeepGapAndAlignTopEdges()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        Assert.Equal(new LayoutRect(306, 100, 160, 140), snap.Apply(new(311, 105, 160, 140)));
    }

    [Fact]
    public void BothAxesCanSnapToDifferentNeighbors()
    {
        var snap = new GroupSnap([new(100, 115, 200, 180), new(90, 15, 400, 79)], [Primary], new());

        Assert.Equal(new LayoutRect(306, 100, 160, 140), snap.Apply(new(311, 105, 160, 140)));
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
        var secondary = new LayoutMonitor("secondary", new(1000, 0, 1000, 800), 144, false);
        var snap = new GroupSnap([new(1100, 100, 200, 180)], [Primary, secondary], new());

        Assert.Equal(new LayoutRect(1309, 100, 160, 140), snap.Apply(new(1322, 105, 160, 140)));
    }

    [Fact]
    public void DistantAndOffscreenEdgesDoNotAttractTheWindow()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(600, 100, 192, 180)], [Primary],
            new() { ScreenEdgeEnabled = false });
        var distant = new LayoutRect(309, 400, 160, 140);
        var nearScreenEdge = new LayoutRect(793, 140, 205, 140);

        Assert.Equal(distant, snap.Apply(distant));
        Assert.Equal(nearScreenEdge, snap.Apply(nearScreenEdge));
        Assert.Equal(306, snap.Apply(new(311, 105, 160, 140)).Left);
    }

    [Theory]
    [InlineData(true, 6)]
    [InlineData(false, 0)]
    public void WorkAreaCornersSnapAndLightBothEdges(bool keepGap, int inset)
    {
        var snap = new GroupSnap([], [Primary], new() { KeepScreenGap = keepGap });
        var raw = new LayoutRect(-2, -2, 200, 140);
        Assert.Equal(new LayoutRect(inset, inset, 200, 140), snap.Apply(raw));
        var glow = snap.GetGlow(raw);
        Assert.Equal(GlowSide.Left, glow.Horizontal?.Edge.Side);
        Assert.Equal(GlowSide.Top, glow.Vertical?.Edge.Side);
        Assert.Equal(new LayoutRect(800 - inset, 660 - inset, 200, 140), snap.Apply(new(795, 655, 200, 140)));
    }

    [Fact]
    public void ScreenEdgesScaleAndReleaseOnTheDestinationMonitor()
    {
        var second = new LayoutMonitor("secondary", new(-1200, 40, 1200, 900), 144, false);
        var snap = new GroupSnap([], [Primary, second], new() { GapDip = 8 });
        Assert.Equal(-1188, snap.Apply(new(-1173, 67, 200, 140)).Left);
        Assert.Equal(52, snap.Apply(new(-1164, 76, 200, 140)).Top);
        var released = new LayoutRect(-1163, 77, 200, 140);
        Assert.Equal(released, snap.Apply(released));
        Assert.Equal(default, snap.GetGlow(released));
        Assert.Equal(8, snap.Apply(new(16, 200, 200, 140)).Left);
    }

    [Theory]
    [InlineData(true, 994, 794)]
    [InlineData(false, 1000, 800)]
    public void ScreenResizeKeepsOppositeCornerAndMinimumSize(bool keepGap, int right, int bottom)
    {
        var snap = new GroupSnap([], [Primary], new() { KeepScreenGap = keepGap });
        var resized = snap.ApplyResize(new(500, 400, 495, 395), GlowSide.Right, GlowSide.Bottom, 140, 100);
        Assert.Equal(new LayoutRect(500, 400, right - 500, bottom - 400), resized);
        Assert.Equal(GlowSide.Right, snap.GetGlow(resized).Horizontal?.Edge.Side);
        var small = new LayoutRect(-1, 200, 140, 100);
        Assert.Equal(small, snap.ApplyResize(small, GlowSide.Left, null, 140, 100));
    }

    [Fact]
    public void DisabledMasterSwitchAlsoDisablesScreenEdges()
    {
        var snap = new GroupSnap([], [Primary], new() { Enabled = false });
        var raw = new LayoutRect(2, 2, 160, 140);
        Assert.Equal(raw, snap.Apply(raw));
        Assert.Equal(raw, snap.ApplyResize(raw, GlowSide.Left, GlowSide.Top, 100, 100));
        Assert.Equal(default, snap.GetGlow(raw));
    }

    [Fact]
    public void GlowRetainsOverlapAndIdentifiesSnappedEdges()
    {
        var snap = new GroupSnap([new(100, 115, 200, 180), new(90, 15, 400, 79)], [Primary], new());
        var raw = new LayoutRect(316, 140, 160, 140);
        snap.Apply(raw);
        var approaching = snap.GetGlow(raw);
        var snapped = snap.GetGlow(snap.Apply(new(311, 105, 160, 140)));

        Assert.InRange(approaching.Horizontal!.Value.Edge.Intensity, 1, 99);
        Assert.False(approaching.Horizontal!.Value.Edge.Snapped);
        Assert.Equal(new SnapGlow(0, new EdgeGlow(GlowSide.Left, 115, 240, 100, Snapped: true)), snapped.Horizontal);
        Assert.Equal(new SnapGlow(1, new EdgeGlow(GlowSide.Top, 306, 466, 100, Snapped: true)), snapped.Vertical);
        Assert.Equal(GlowSide.Right, snapped.Horizontal!.Value.Edge.Opposite.Side);
    }

    [Theory]
    [InlineData(317, false)]
    [InlineData(316, true)]
    [InlineData(296, true)]
    [InlineData(295, false)]
    public void GlowStartsAtSnapDistanceBeforeRelease(int left, bool visible)
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());
        var raw = new LayoutRect(left, 140, 160, 140);
        snap.Apply(raw);
        var glow = snap.GetGlow(raw).Horizontal;
        Assert.Equal(visible, glow.HasValue);
        if (visible) Assert.InRange(glow!.Value.Edge.Intensity, 80, 100);
    }

    [Fact]
    public void GlowFollowsTheLockedEdgeUntilRelease()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());
        foreach (int left in new[] { 316, 322, 323 })
        {
            var raw = new LayoutRect(left, 140, 160, 140);
            snap.Apply(raw);
            Assert.Equal(left <= 322, snap.GetGlow(raw).Horizontal.HasValue);
        }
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
    public void ResizingBottomDoesNotLightUpUnchangedGaps()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(306, 286, 200, 260)], [Primary], new());

        var resized = snap.ApplyResize(new(100, 286, 200, 160), null, GlowSide.Bottom, 140, 100);

        Assert.Equal(default, snap.GetGlow(resized));
    }

    [Fact]
    public void BottomResizeSnapsToGapBeforeReleaseAndLightsOnlyFacingEdges()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(120, 540, 200, 160)], [Primary], new());

        Assert.Equal(523, Resize(523).Bottom);
        var snapped = Resize(524);
        Assert.Equal(new LayoutRect(100, 286, 200, 248), snapped);
        var glow = snap.GetGlow(snapped);
        Assert.Null(glow.Horizontal);
        Assert.Equal(new SnapGlow(1, new EdgeGlow(GlowSide.Bottom, 120, 300, 100, Snapped: true)), glow.Vertical);
        Assert.Equal(534, Resize(550).Bottom);
        var released = Resize(551);
        Assert.Equal(551, released.Bottom);
        Assert.Equal(default, snap.GetGlow(released));
        Assert.Equal(545, Resize(545).Bottom);
        Assert.Equal(534, Resize(544).Bottom);

        LayoutRect Resize(int bottom) => snap.ApplyResize(new(100, 286, 200, bottom - 286), null, GlowSide.Bottom, 140, 100);
    }

    [Fact]
    public void TopLeftResizeKeepsOppositeCornerAndBothNeighborGaps()
    {
        var snap = new GroupSnap([new(100, 300, 180, 180), new(300, 100, 180, 180)], [Primary],
            new() { GapDip = 12, ScreenEdgeEnabled = false });

        var resized = snap.ApplyResize(new(298, 285, 202, 215), GlowSide.Left, GlowSide.Top, 140, 100);

        Assert.Equal(new LayoutRect(292, 292, 208, 208), resized);
        var glow = snap.GetGlow(resized);
        Assert.Equal(new SnapGlow(0, new EdgeGlow(GlowSide.Left, 300, 480, 100, Snapped: true)), glow.Horizontal);
        Assert.Equal(new SnapGlow(1, new EdgeGlow(GlowSide.Top, 300, 480, 100, Snapped: true)), glow.Vertical);
    }

    [Fact]
    public void RightResizeScalesGapAndSnapDistanceEvenWithGlowDisabled()
    {
        var secondary = new LayoutMonitor("secondary", new(1000, 0, 1000, 800), 144, false);
        var snap = new GroupSnap([new(1500, 150, 200, 180)], [Primary, secondary], new() { GlowEnabled = false });

        var resized = snap.ApplyResize(new(1200, 100, 276, 160), GlowSide.Right, null, 140, 100);

        Assert.Equal(new LayoutRect(1200, 100, 291, 160), resized);
        Assert.Equal(default, snap.GetGlow(resized));
    }

    [Fact]
    public void ResizeGapRequiresOverlappingSidesAndRoomForMinimumSize()
    {
        var snap = new GroupSnap([new(300, 200, 200, 180)], [Primary], new());
        var diagonal = new LayoutRect(100, 380, 190, 120);
        var tooSmall = new LayoutRect(160, 200, 140, 120);

        Assert.Equal(diagonal, snap.ApplyResize(diagonal, GlowSide.Right, null, 140, 100));
        Assert.Equal(tooSmall, snap.ApplyResize(tooSmall, GlowSide.Right, null, 140, 100));
        Assert.Equal(default, snap.GetGlow(tooSmall));
    }

    [Fact]
    public void ResizingLeftEdgeAlignsStackedGroupsAndHoldsUntilReleaseDistance()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        var aligned = Apply(108);
        Assert.Equal(new LayoutRect(100, 286, 200, 140), aligned);
        Assert.Equal(new SnapGlow(0, new EdgeGlow(GlowSide.Top, 100, 300, 100, Snapped: true)),
            snap.GetGlow(aligned).Vertical);
        Assert.Equal(100, Apply(116).Left);
        Assert.Equal(117, Apply(117).Left);
        Assert.Equal(111, Apply(111).Left);
        Assert.Equal(100, Apply(109).Left);

        LayoutRect Apply(int left) => snap.ApplyResize(new(left, 286, 300 - left, 140), GlowSide.Left, null, 140, 100);
    }

    [Fact]
    public void ResizingBottomEdgeAlignsGroupsSideBySide()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180)], [Primary], new());

        Assert.Equal(new LayoutRect(306, 100, 160, 180),
            snap.ApplyResize(new(306, 100, 160, 173), null, GlowSide.Bottom, 140, 100));
    }

    [Fact]
    public void CornerResizeCanAlignWithDifferentNeighborsOnBothAxes()
    {
        var snap = new GroupSnap([new(100, 100, 200, 180), new(306, 0, 200, 94)], [Primary], new());

        Assert.Equal(new LayoutRect(306, 100, 194, 160),
            snap.ApplyResize(new(312, 106, 188, 154), GlowSide.Left, GlowSide.Top, 140, 100));
    }

    [Fact]
    public void ResizingDoesNotAlignWithDistantGroupsOrShrinkBelowMinimumSize()
    {
        var snap = new GroupSnap([new(100, 100, 130, 180)], [Primary], new());
        var tooNarrow = new LayoutRect(90, 286, 140, 140);
        var distant = new LayoutRect(108, 350, 160, 140);

        Assert.Equal(tooNarrow, snap.ApplyResize(tooNarrow, GlowSide.Left, null, 140, 100));
        Assert.Equal(distant, snap.ApplyResize(distant, GlowSide.Left, null, 140, 100));
    }

    [Fact]
    public void ResizeAlignmentUsesMonitorDpiAndHonorsDisabledSnapping()
    {
        var secondary = new LayoutMonitor("secondary", new(1000, 0, 1000, 800), 144, false);
        var raw = new LayoutRect(1114, 289, 236, 140);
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
    public void ReenteringDuringFadeResumesAtVisibleStrength()
    {
        var fade = new EdgeGlowFade();
        var edge = new EdgeGlow(GlowSide.Right, 30, 230, 100, Snapped: true);
        fade.Set(edge, 0);
        fade.Set(null, 200);
        int? halfway = fade.Sample(270)?.Intensity;
        Assert.Equal(50, halfway);
        fade.Set(edge, 270);
        Assert.Equal(halfway, fade.Sample(270)?.Intensity);
        Assert.Equal(100, fade.Sample(365)?.Intensity);
        Assert.False(fade.NeedsFrames(365));
    }

    [Fact]
    public void SnappedEdgeHoldsFullStrengthForCompositorAndFadesOnRelease()
    {
        var fade = new EdgeGlowFade();
        var edge = new EdgeGlow(GlowSide.Left, 100, 240, 100, Snapped: true);
        fade.Set(edge, 100);
        Assert.Equal(100, fade.Sample(195)?.Intensity);
        fade.Set(edge with { End = 230 }, 200);
        Assert.Equal(100, fade.Sample(400)?.Intensity);
        Assert.False(fade.NeedsFrames(400));

        fade.Set(null, 410);
        Assert.Equal(50, fade.Sample(480)?.Intensity);
        Assert.Null(fade.Sample(550));
    }
}
