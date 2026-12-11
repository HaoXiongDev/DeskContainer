using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupCollapseTests
{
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
}
