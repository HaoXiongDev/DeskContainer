using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupTabsTests
{
    [Fact]
    public void MergeOverlapUsesTheSmallerWindowAndExcludesTouchingEdges()
    {
        var target = new LayoutRect(-600, 0, 600, 400);
        Assert.Equal(0, GroupTabs.MergeOverlap(new(0, 100, 100, 100), target));
        Assert.True(GroupTabs.MergeOverlap(new(-9, 100, 100, 100), target) < GroupTabs.MergeThreshold);
        Assert.Equal(GroupTabs.MergeThreshold, GroupTabs.MergeOverlap(new(-10, 100, 100, 100), target));
        Assert.Equal(1, GroupTabs.MergeOverlap(new(-40, 100, 30, 30), target));
    }

    [Fact]
    public void InitialWindowFitsAndCentersInAHighDpiSecondaryWorkArea()
    {
        var workArea = new LayoutRect(-1280, 40, 1280, 900);
        var bounds = workArea.CenteredWindow(LayoutScale.ToPixels(1040, 144),
            LayoutScale.ToPixels(760, 144), LayoutScale.ToPixels(16, 144));
        Assert.Equal(new LayoutRect(-1256, 64, 1232, 852), bounds);
        Assert.Equal(workArea.Center, bounds.Center);
    }

    [Fact]
    public void TabHitTestingMatchesTheDrawnBoundsAndScrolledOffset()
    {
        var strip = GroupTabStrip.Measure(551, 12, 4, 144);
        Assert.True(strip.ArrowWidth > 0);
        Assert.Equal(4, strip.First);
        for (int slot = 0; slot < strip.Visible; slot++)
        {
            var bounds = strip.BoundsFor(slot, 8, 32);
            Assert.Equal(4 + slot, strip.IndexAt(bounds.Left));
            Assert.Equal(4 + slot, strip.IndexAt(bounds.Right - 1));
        }
        Assert.Equal(-1, strip.IndexAt(strip.Right));
    }

    [Fact]
    public void MergeKeepsBothGroupsAndRestoresTabOrderAndSelection()
    {
        using var workspace = new TestWorkspace();
        var source = new DesktopGroup { Title = "截图", Members = ["screenshots"] };
        var target = new DesktopGroup { Title = "项目资料", Members = ["documents"], X = 240 };
        var layout = new DesktopLayout { Groups = [source, target] };
        Assert.Equal(2, GroupTabs.Windows(layout).Count());

        Assert.True(GroupTabs.Merge(layout, source.Id, target.Id));
        var merged = Assert.Single(GroupTabs.Windows(layout));
        Assert.Equal(target, merged.Anchor);
        Assert.Equal(source, merged.Active);
        Assert.Equal([target, source], merged.Tabs);
        Assert.True(GroupTabs.Reorder(layout, source.Id, target.Id));
        Assert.True(GroupTabs.Select(layout, target.Id));
        workspace.LayoutStore.Save(layout);

        var reloaded = workspace.LayoutStore.Load();
        var window = Assert.Single(GroupTabs.Windows(reloaded));
        Assert.Equal(DesktopLayout.TabSchemaVersion, reloaded.SchemaVersion);
        Assert.Equal(target.Id, window.Anchor.Id);
        Assert.Equal(240, window.Anchor.X);
        Assert.Equal(target.Id, window.Active.Id);
        Assert.Equal([source.Id, target.Id], window.Tabs.Select(group => group.Id));
        Assert.Equal(["screenshots", "documents"], window.Tabs.SelectMany(group => group.Members));
        Assert.True(DesktopTakeoverLayout.CurrentReferences(reloaded, _ => null)
            .SetEquals(["screenshots", "documents"]));
    }

    [Fact]
    public void DetachingTheAnchorLeavesTheRemainingTabAtTheSharedBounds()
    {
        var tab = new DesktopGroup { Title = "截图", X = 0, Height = 120 };
        var anchor = new DesktopGroup { Title = "项目资料", MonitorId = "DISPLAY2", X = 80, Height = 340 };
        var layout = new DesktopLayout { Groups = [anchor, tab] };
        GroupTabs.Merge(layout, tab.Id, anchor.Id);
        GroupTabs.Select(layout, anchor.Id);

        Assert.True(GroupTabs.Detach(layout, anchor.Id));
        Assert.Null(layout.TabSets);
        Assert.Equal(2, GroupTabs.Windows(layout).Count());
        Assert.Equal(("DISPLAY2", 80d, 340d), (tab.MonitorId, tab.X, tab.Height));
    }

    [Fact]
    public void DuplicateTabsAreRejectedEvenWithValidAnchors()
    {
        var first = new DesktopGroup();
        var second = new DesktopGroup();
        var third = new DesktopGroup();
        var layout = new DesktopLayout { Groups = [first, second, third] };
        GroupTabs.Merge(layout, second.Id, first.Id);
        Assert.True(GroupTabs.IsValid(layout, new HashSet<Guid> { first.Id, second.Id, third.Id }));

        layout.TabSets!.Add(new() { AnchorId = third.Id, ActiveId = third.Id, GroupIds = [third.Id, second.Id] });
        Assert.False(GroupTabs.IsValid(layout, new HashSet<Guid> { first.Id, second.Id, third.Id }));
    }
}
