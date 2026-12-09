using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DockLayoutTests
{
    [Fact]
    public void MagnificationKeepsTheMiddleTileCenteredAndInsertionUsesStableSlots()
    {
        var dock = DockLayout.Measure(new(-800, 0, 800, 600), 580, 3, expanded: false, 96);
        Assert.Equal(new LayoutRect(-609, 435, 418, 145), dock.Bounds);
        var targets = new DockTileTarget[3];

        Assert.Equal(188, dock.Arrange(targets, double.NaN, magnify: false));
        Assert.Equal([new(153, 48), new(209, 48), new(265, 48)], targets);

        Assert.True(dock.Arrange(targets, 209, magnify: true) > 188);
        Assert.Equal(209, targets[1].Center, precision: 8);
        Assert.True(targets[1].Size > targets[0].Size);
        Assert.Equal(2, DockLayout.InsertionIndex(265, dock.Bounds.Width, dock.Slot, targets.Length));
        Assert.Equal(0, DockLayout.InsertionIndex(-20, dock.Bounds.Width, dock.Slot, targets.Length));
    }

    [Fact]
    public void ReorderKeepsItemsPinnedSinceTheDragStarted()
    {
        DockItem[] current = [new(DockItemKind.Explorer), new(DockItemKind.Settings), new(DockItemKind.Pictures)];
        DockItem[] requested = [new(DockItemKind.Settings), new(DockItemKind.Documents), new(DockItemKind.Explorer)];

        Assert.Equal([current[1], current[0], current[2]], DockItemOrder.Reorder(current, requested));
    }
}
