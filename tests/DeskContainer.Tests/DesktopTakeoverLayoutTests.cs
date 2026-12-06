using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopTakeoverLayoutTests
{
    private static readonly DesktopIconIdentity Identity = new(7, 42);

    [Fact]
    public void VersionTwoKeepsLegacyOrderStorageAndLooseCoordinates()
    {
        using var workspace = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        group.Members = ["first", "stored"];
        group.MovedItems = [new() { OriginalPath = "original", CurrentPath = "stored" }];
        workspace.LayoutStore.Save(layout);

        var updated = workspace.LayoutStore.Load();
        DesktopTakeoverLayout.Put(updated, new("loose", "DISPLAY1", 140, 90, Identity));
        workspace.LayoutStore.Save(updated);

        var reloaded = workspace.LayoutStore.Load();
        Assert.Equal(DesktopLayout.CurrentSchemaVersion, reloaded.SchemaVersion);
        Assert.Equal(["first", "stored"], reloaded.Groups.Single().Members);
        Assert.Equal("original", reloaded.Groups.Single().MovedItems.Single().OriginalPath);
        Assert.Equal(new DesktopIconPlacement("loose", "DISPLAY1", 140, 90, Identity), reloaded.DesktopIcons.Single());
    }

    [Fact]
    public void MissingAndReplacedItemsKeepTheOldReferenceUntilUserDecides()
    {
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: false);
        group.Members = ["before", "recorded", "after"];
        var recorded = new DesktopIconPlacement("recorded", "DISPLAY1", 12, 34, Identity);
        DesktopTakeoverLayout.Put(layout, recorded);
        var replacement = new TakeoverDesktopItem("recorded", null, new(7, 43));

        Assert.False(DesktopTakeoverLayout.Reconcile(layout, new Dictionary<string, TakeoverDesktopItem>(),
            _ => throw new InvalidOperationException()));
        Assert.False(DesktopTakeoverLayout.Reconcile(layout, new Dictionary<string, TakeoverDesktopItem> { ["recorded"] = replacement },
            _ => throw new InvalidOperationException()));
        Assert.False(DesktopTakeoverLayout.SameIdentity(recorded, replacement));
        Assert.Equal(["before", "recorded", "after"], group.Members);
        Assert.Equal(recorded, layout.DesktopIcons.Single());
    }

    [Fact]
    public void AConfirmedRenameRetainsTheOriginalSlotAndPosition()
    {
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: false);
        group.Members = ["before", "old", "after"];
        var original = new DesktopIconPlacement("old", "DISPLAY1", 12, 34, Identity);
        DesktopTakeoverLayout.Put(layout, original);
        var renamed = new TakeoverDesktopItem("new", null, Identity);

        Assert.True(DesktopTakeoverLayout.Reconcile(layout, new Dictionary<string, TakeoverDesktopItem> { ["new"] = renamed },
            _ => throw new InvalidOperationException()));
        Assert.Equal(["before", "new", "after"], group.Members);
        Assert.Equal(original with { ParsingName = "new" }, layout.DesktopIcons.Single());
    }
}
