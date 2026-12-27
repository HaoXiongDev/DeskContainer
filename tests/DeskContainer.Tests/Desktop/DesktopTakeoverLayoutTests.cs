using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopTakeoverLayoutTests
{
    [Fact]
    public void MissingGroupIconsNotifyOnceAfterTwoCompleteReads()
    {
        var notices = new MissingIconNotices();
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "kept.lnk" };
        Assert.Equal((false, 0), notices.Observe(["KEPT.lnk"], kept));
        Assert.Equal((true, 0), notices.Observe(["app.lnk", "temporary.lnk"], kept));
        Assert.Equal((true, 1), notices.Observe(["APP.lnk", "other.lnk"], kept));
        Assert.Equal((false, 1), notices.Observe(["app.lnk", "other.lnk"], kept));
        Assert.Equal((false, 0), notices.Observe(["app.lnk", "other.lnk"], kept));
        Assert.Equal((false, 0), notices.Observe([], kept));
        Assert.Equal((true, 0), notices.Observe(["app.lnk"], kept));
        Assert.Equal((false, 1), notices.Observe(["app.lnk"], kept));
    }

    [Fact]
    public void ReconnectingDiscardsUnconfirmedLossesWithoutRepeatingNotices()
    {
        var notices = new MissingIconNotices();
        var kept = new HashSet<string>();
        notices.Observe(["old.lnk"], kept);
        Assert.Equal((true, 1), notices.Observe(["old.lnk", "new.lnk"], kept));
        notices.Reset();
        Assert.Equal((true, 0), notices.Observe(["old.lnk", "new.lnk"], kept));
        Assert.Equal((false, 1), notices.Observe(["old.lnk", "new.lnk"], kept));
    }

    [Fact]
    public void ClipLeavesOverlappingUngroupedAndUnidentifiedIconsVisible()
    {
        DesktopIconArea[] icons =
        [
            new("grouped", new(0, 0, 20, 20)),
            new("ungrouped", new(19, 0, 20, 20)),
            new("paired", new(40, 0, 20, 20)),
            new("neighbor", new(45, 0, 20, 20)),
            new("unresolved", new(70, 0, 20, 20)),
            new(null, new(72, 0, 10, 10)),
        ];
        var grouped = new HashSet<string>(["GROUPED", "PAIRED", "NEIGHBOR", "UNRESOLVED"], StringComparer.OrdinalIgnoreCase);

        Assert.Equal([icons[2].Bounds, icons[3].Bounds], DesktopTakeoverLayout.ClipAreas(icons, grouped));
    }

    private static readonly DesktopIconIdentity Identity = new(7, 42);

    [Fact]
    public void RetiredModePreferenceDoesNotChangeTheExistingGroup()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.DataDirectory, "layout.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 2,
              "groupOnlyDrawingEnabled": false,
              "groups": [{
                "id": "9057588c-9236-4f52-a767-ec6b8116812b",
                "title": "Existing group",
                "moveShortcutsOnDrop": true,
                "members": ["shortcut.lnk"]
              }]
            }
            """);
        var layout = workspace.LayoutStore.Load();
        Assert.False(workspace.LayoutStore.ReadOnly);
        Assert.Equal(["shortcut.lnk"], layout.Groups.Single().Members);
        workspace.LayoutStore.Save(layout);

        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(saved.RootElement.TryGetProperty("groupOnlyDrawingEnabled", out _));
        Assert.Equal(["shortcut.lnk"], workspace.LayoutStore.Load().Groups.Single().Members);
    }

    [Fact]
    public void VersionTwoPreservesLegacyRecordsWithoutTreatingThemAsDesktopReferences()
    {
        using var workspace = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group);
        string partition = Path.Combine(workspace.Root, "Old partition");
        Directory.CreateDirectory(partition);
        string stored = Path.Combine(partition, "old.txt");
        string original = Path.Combine(workspace.Root, "old.txt");
        File.WriteAllText(stored, "legacy contents");
        group.FolderPath = partition;
        group.Members = ["first", stored];
        group.MovedItems = [new() { OriginalPath = original, CurrentPath = stored }];
        workspace.LayoutStore.Save(layout);

        var updated = workspace.LayoutStore.Load();
        DesktopTakeoverLayout.Put(updated, new("loose", "DISPLAY1", 140, 90, Identity));
        workspace.LayoutStore.Save(updated);

        var reloaded = workspace.LayoutStore.Load();
        Assert.Equal(DesktopLayout.DesktopIconSchemaVersion, reloaded.SchemaVersion);
        var reloadedGroup = reloaded.Groups.Single();
        Assert.Equal(["first", stored], reloadedGroup.Members);
        Assert.Equal(["first"], DesktopTakeoverLayout.ReferenceMembers(reloadedGroup));
        Assert.Equal(partition, reloadedGroup.FolderPath);
        Assert.Equal(original, reloadedGroup.MovedItems.Single().OriginalPath);
        Assert.Equal("legacy contents", File.ReadAllText(stored));
        Assert.False(File.Exists(original));
        Assert.Equal(new DesktopIconPlacement("loose", "DISPLAY1", 140, 90, Identity), reloaded.DesktopIcons.Single());
    }

    [Fact]
    public void AReplacementAtTheSamePathDoesNotMatchTheStoredIdentity()
    {
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group);
        group.Members = ["before", "recorded", "after"];
        var recorded = new DesktopIconPlacement("recorded", "DISPLAY1", 12, 34, Identity);
        DesktopTakeoverLayout.Put(layout, recorded);
        var replacement = new DesktopIconIdentity(7, 43);

        Assert.False(DesktopTakeoverLayout.SameIdentity(recorded, replacement));
        Assert.Equal(["before", "recorded", "after"], group.Members);
        Assert.Equal(recorded, layout.DesktopIcons.Single());
    }

}
