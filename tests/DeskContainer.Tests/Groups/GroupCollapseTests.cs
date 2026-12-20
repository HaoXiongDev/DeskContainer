using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupCollapseTests
{
    [Theory]
    [InlineData(GroupMotion.Feedback)]
    [InlineData(GroupMotion.Fast)]
    [InlineData(GroupMotion.Normal)]
    public void MotionReversesFromPresentedStateAndSettlesOnTime(float duration)
    {
        var motion = new GroupMotion(0);
        motion.Retarget(1, duration);
        motion.Advance(duration * 0.4f);
        float value = motion.Value, velocity = motion.Velocity;
        Assert.InRange(value, 0.4f, 1);
        motion.Retarget(0, duration);
        Assert.Equal(value, motion.Value);
        Assert.Equal(velocity, motion.Velocity);
        motion.Advance(duration * 0.001f);
        Assert.True(motion.Value > value);
        motion.Advance(duration);
        Assert.False(motion.IsMoving);
        Assert.Equal(0, motion.Value);
        Assert.Equal(0, motion.Velocity);
    }

    [Fact]
    public void FastSettingCoversMoreDistanceInBothDirections()
    {
        foreach (var (start, end) in new[] { (0, 1), (1, 0) })
        {
            var moderate = new GroupMotion(start);
            var fast = moderate;
            moderate.Retarget(end, GroupWindow.CollapseResponse(CollapseAnimationSpeed.Moderate, end == 1));
            fast.Retarget(end, GroupWindow.CollapseResponse(CollapseAnimationSpeed.Fast, end == 1));
            for (int frame = 0; frame < 5; frame++)
            {
                fast.Advance(0.016f);
                moderate.Advance(0.016f);
            }
            Assert.True(Math.Abs(fast.Value - start) - Math.Abs(moderate.Value - start) > 0.15f);
        }
    }

    [Fact]
    public void RetargetKeepsCurrentHeightAndVelocityAndCanReverse()
    {
        var spring = new GroupSpring(1);
        spring.Retarget(0);
        spring.Advance(0.033f, 0.36f, 0.82f);
        float height = spring.Value, velocity = spring.Velocity;
        Assert.InRange(height, 0.8f, 0.99f);
        Assert.True(velocity < 0);

        spring.Retarget(1);
        Assert.Equal(height, spring.Value);
        Assert.Equal(velocity, spring.Velocity);
        spring.Advance(0.001f, 0.36f, 0.82f);
        Assert.True(spring.Value < height);
        for (int frame = 0; frame < 60 && spring.IsMoving; frame++)
            spring.Advance(0.016f, 0.36f, 0.82f);
        Assert.False(spring.IsMoving);
        Assert.Equal(1, spring.Value);
    }

    [Fact]
    public void LongFrameUsesBoundedStep()
    {
        var delayed = new GroupSpring(0);
        delayed.Retarget(1);
        var regular = delayed;
        delayed.Advance(1, 0.24f, 0.88f);
        regular.Advance(0.033f, 0.24f, 0.88f);
        Assert.Equal(regular.Value, delayed.Value);
        Assert.Equal(regular.Velocity, delayed.Velocity);
    }

    [Theory]
    [InlineData(-850, 240, -850)]
    [InlineData(-270, 240, -450)]
    [InlineData(-500, 760, -940)]
    public void ExpandRespectsWorkAreaOnMonitorAbovePrimary(int titleTop, int height, int expectedTop)
    {
        var workArea = new LayoutRect(-1600, -1000, 1600, 820);
        var group = new LayoutRect(-950, titleTop, 300, height);
        Assert.Equal(expectedTop, GroupCollapse.ExpandedTop(group, 60, workArea));
    }

    [Fact]
    public void DisplayChangesRestoreFromLogicalBoundsWithoutAccumulatingRounding()
    {
        var group = new DesktopGroup { X = 1050, Y = 214, Width = 432, Height = 233 };
        var large = new LayoutMonitor("main", new(0, 0, 2560, 1380), 120, true);
        var small = new LayoutMonitor("main", new(0, 0, 1280, 720), 144, true);
        var expected = new LayoutRect(1312, 268, 540, 291);
        Assert.Equal(expected, GroupPlacement.RestoreBounds(group, large, default));
        Assert.Equal(new LayoutRect(632, 321, 648, 350), GroupPlacement.RestoreBounds(group, small, default));
        Assert.Equal(expected, GroupPlacement.RestoreBounds(group, large, default));
    }

    [Fact]
    public void FoldedGroupNearBottomPreservesExpandedSizeWhenSaved()
    {
        using var workspace = new TestWorkspace();
        var store = new LayoutStore(workspace.Root);
        var monitor = new LayoutMonitor("main", new(0, 0, 1920, 1080), 144, true);
        var group = new DesktopGroup { X = 40, Y = 670, Width = 240, Height = 220 };
        var layout = new DesktopLayout { Groups = [group] };
        store.Save(layout);
        Assert.False(Assert.Single(store.Load().Groups).IsCollapsed);
        group.IsCollapsed = true;
        store.Save(layout);

        var restored = Assert.Single(store.Load().Groups);
        var bounds = GroupPlacement.RestoreBounds(restored, monitor, new(210, 150), keepTitleInWorkArea: true);
        Assert.True(restored.IsCollapsed);
        Assert.Equal(330, bounds.Height);
        Assert.Equal(1005, bounds.Top);
        Assert.Equal(735, GroupCollapse.ExpandedTop(bounds, 60, monitor.WorkArea));
    }

    [Fact]
    public void CollapseSettingsRoundTripAndSurviveOtherWrites()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, "{}");
        var defaults = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.True(defaults.EnableCollapse);
        Assert.Equal(CollapseAnimationSpeed.Moderate, defaults.CollapseAnimationSpeed);

        AppSettingsStore.Save(path, new() { EnableCollapse = false, CollapseAnimationSpeed = CollapseAnimationSpeed.Fast });
        AppSettingsStore.Update(path, settings => settings.WithGroupTitle(Guid.NewGuid(), "资料"));
        var saved = AppSettingsStore.LoadOrCreate(workspace.Root, out notice);
        Assert.Null(notice);
        Assert.False(saved.EnableCollapse);
        Assert.Equal(CollapseAnimationSpeed.Fast, saved.CollapseAnimationSpeed);
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("Fast", json.RootElement.GetProperty("collapseAnimationSpeed").GetString());
    }

    [Theory]
    [InlineData(0f, 0f, 0f, true)]
    [InlineData(-0.1f, 10f, 0f, false)]
    [InlineData(100f, 50f, 0f, false)]
    [InlineData(0.5f, 0.5f, 8f, false)]
    [InlineData(99.5f, 0.5f, 8f, false)]
    [InlineData(0.5f, 99.5f, 8f, false)]
    [InlineData(99.5f, 99.5f, 8f, false)]
    [InlineData(3f, 3f, 8f, true)]
    [InlineData(0f, 50f, 8f, true)]
    [InlineData(50f, 50f, 8f, true)]
    public void RoundedRectHitTestRespectsCornerArcs(float x, float y, float radius, bool expected)
    {
        Assert.Equal(expected, LayoutGeometry.ContainsRoundedRect(x, y, 100f, 100f, radius));
    }
}
