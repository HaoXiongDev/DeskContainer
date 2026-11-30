using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class RecoverableMoveTests
{
    [Fact]
    public void MoveIn_EditInsideZone_RestoreToDesktop_AndUndoLastMoveIn_UseLatestCopy()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string note = Path.Combine(ws.UserDesktop, "Memo.txt");
        File.WriteAllText(note, "version 1");
        string folder = ws.CreateSampleFolder(ws.UserDesktop, "WorkDir", "v1");

        var mover = ws.CreateMover();
        var moved = mover.MoveIntoGroup(layout, group.Id, [note, folder]);
        Assert.False(moved.HasIssues);
        Assert.True(mover.HasUndoableMoveIn(moved.Layout, group.Id));

        // User edits the file inside the zone folder; restore must bring back the edited version.
        string movedNote = moved.Items[0].ActualPath!;
        File.WriteAllText(movedNote, "version 2 edited");

        var restoredOne = mover.RestoreItems(moved.Layout, group.Id, [movedNote]);
        Assert.False(restoredOne.HasIssues);
        Assert.True(File.Exists(note));
        Assert.Equal("version 2 edited", File.ReadAllText(note));
        Assert.False(File.Exists(movedNote));
        Assert.Single(restoredOne.Layout.Groups[0].MovedItems);
        Assert.True(mover.HasUndoableMoveIn(restoredOne.Layout, group.Id));

        var undone = mover.UndoLastMoveIn(restoredOne.Layout, group.Id);
        Assert.False(undone.HasIssues);
        Assert.True(Directory.Exists(folder));
        Assert.Equal("{\"tag\":\"v1\"}", File.ReadAllText(Path.Combine(folder, "Nested", "data.json")));
        Assert.Empty(undone.Layout.Groups[0].MovedItems);
        Assert.Empty(undone.Layout.Groups[0].Members);
        Assert.False(mover.HasUndoableMoveIn(undone.Layout));
    }

    [Fact]
    public void NameConflict_OnMoveInAndRestore_KeepsExistingFilesAndFolders()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        var mover = ws.CreateMover();
        string zoneFolder = mover.EnsureGroupFolder(group, layout);
        ws.LayoutStore.Save(layout);

        string existingFileInZone = ws.CreateUrl(zoneFolder, "Same.url", "https://existing.example/");
        string existingFolderInZone = ws.CreateSampleFolder(zoneFolder, "Proj.v1", "zone-existing");

        string desktopFile = ws.CreateUrl(ws.UserDesktop, "Same.url", "https://moved.example/");
        string desktopFolder = ws.CreateSampleFolder(ws.UserDesktop, "Proj.v1", "moved");

        var moved = mover.MoveIntoGroup(layout, group.Id, [desktopFile, desktopFolder]);
        Assert.True(moved.HasRenames);
        string renamedFileInZone = Path.Combine(zoneFolder, "Same (2).url");
        string renamedFolderInZone = Path.Combine(zoneFolder, "Proj.v1 (2)");
        Assert.Equal(renamedFileInZone, moved.Items[0].ActualPath);
        Assert.Equal(renamedFolderInZone, moved.Items[1].ActualPath);
        Assert.Contains("existing.example", File.ReadAllText(existingFileInZone));
        Assert.Contains("zone-existing", File.ReadAllText(Path.Combine(existingFolderInZone, "readme.txt")));

        // Recreate conflicting entries on Desktop before restoring.
        string newDesktopFile = ws.CreateUrl(ws.UserDesktop, "Same.url", "https://desktop-keep.example/");
        string newDesktopFolder = ws.CreateSampleFolder(ws.UserDesktop, "Proj.v1", "desktop-keep");

        var restored = mover.RestoreItems(moved.Layout, group.Id, [renamedFileInZone, renamedFolderInZone]);
        Assert.True(restored.HasRenames);
        string restoredFile = Path.Combine(ws.UserDesktop, "Same (2).url");
        string restoredFolder = Path.Combine(ws.UserDesktop, "Proj.v1 (2)");
        Assert.Equal(restoredFile, restored.Items[0].ActualPath);
        Assert.Equal(restoredFolder, restored.Items[1].ActualPath);
        Assert.Contains("desktop-keep.example", File.ReadAllText(newDesktopFile));
        Assert.Contains("desktop-keep", File.ReadAllText(Path.Combine(newDesktopFolder, "readme.txt")));
        Assert.Contains("moved.example", File.ReadAllText(restoredFile));
        Assert.Contains("moved", File.ReadAllText(Path.Combine(restoredFolder, "readme.txt")));
    }

    [Fact]
    public void RemoveGroup_CopiesAllToDesktopIncludingManualFilesAndRecyclesZone_OrRetainsOnPartialFailure()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string lnkA = ws.CreateLnk(ws.UserDesktop, "Alpha.lnk");
        string folderB = ws.CreateSampleFolder(ws.UserDesktop, "FolderBeta", "beta");

        var mover = ws.CreateMover();
        var moved = mover.MoveIntoGroup(layout, group.Id, [lnkA, folderB]);
        string zoneFolder = moved.Layout.Groups[0].FolderPath;

        // User also placed an untracked file directly into the zone folder via Explorer.
        string manualFile = Path.Combine(zoneFolder, "ManualExtra.txt");
        File.WriteAllText(manualFile, "manual extra");

        // Simulate failure when copying FolderBeta back to Desktop during RemoveGroup.
        string movedFolderB = moved.Layout.Groups[0].MovedItems[1].CurrentPath;
        ws.Environment.FailCopySourceErrors[movedFolderB] = 32; // ERROR_SHARING_VIOLATION

        var partialRemove = mover.RestoreItems(moved.Layout, group.Id,
            moved.Layout.Groups[0].MovedItems.Select(item => item.CurrentPath).ToArray(),
            removeGroupIfEmpty: true);

        Assert.False(partialRemove.GroupRemoved);
        Assert.True(partialRemove.HasIssues);
        Assert.True(Directory.Exists(zoneFolder));
        Assert.True(File.Exists(lnkA));
        Assert.True(File.Exists(Path.Combine(ws.UserDesktop, "ManualExtra.txt")));
        Assert.True(Directory.Exists(movedFolderB));
        Assert.Single(partialRemove.Layout.Groups);
        Assert.Single(partialRemove.Layout.Groups[0].MovedItems);

        // Clear the lock and retry RemoveGroup: remaining folder copies back, group is removed, and zone folder goes to Recycle Bin.
        ws.Environment.FailCopySourceErrors.Remove(movedFolderB);
        var fullRemove = mover.RestoreItems(partialRemove.Layout, group.Id,
            [movedFolderB],
            removeGroupIfEmpty: true);

        Assert.True(fullRemove.GroupRemoved);
        Assert.False(fullRemove.HasIssues);
        Assert.True(Directory.Exists(folderB));
        Assert.Equal("root-beta", File.ReadAllText(Path.Combine(folderB, "readme.txt")));
        Assert.Empty(fullRemove.Layout.Groups);
        Assert.False(Directory.Exists(zoneFolder));
        Assert.Contains(ws.Environment.RecycledItems, item =>
            string.Equals(item.Source, zoneFolder, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(item.RecycledCopy));
    }

    [Fact]
    public void TransferBetweenGroups_PreservesOriginalDesktopPath_AndFilesRemainDiscoverableWithoutLayout()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group1, moveShortcutsOnDrop: true, title: "分区一");
        var group2 = new DesktopGroup { Id = Guid.NewGuid(), Title = "分区二", MonitorId = "DISPLAY1", MoveShortcutsOnDrop = true };
        layout.Groups.Add(group2);
        ws.LayoutStore.Save(layout);

        string lnk = ws.CreateLnk(ws.UserDesktop, "Tool.lnk");
        var mover = ws.CreateMover();
        var moved = mover.MoveIntoGroup(layout, group1.Id, [lnk]);
        string pathInGroup1 = moved.Items[0].ActualPath!;

        var transferred = mover.TransferMovedItems(moved.Layout, group1.Id, group2.Id, [pathInGroup1]);
        Assert.False(transferred.HasIssues);
        string pathInGroup2 = transferred.Items[0].ActualPath!;
        Assert.True(File.Exists(pathInGroup2));
        Assert.False(File.Exists(pathInGroup1));
        Assert.Empty(transferred.Layout.Groups[0].MovedItems);
        Assert.Single(transferred.Layout.Groups[1].MovedItems);
        Assert.Equal(lnk, transferred.Layout.Groups[1].MovedItems[0].OriginalPath);

        // Even if layout.json is deleted, the real file lives in the user-visible zone folder.
        File.Delete(Path.Combine(ws.DataDirectory, "layout.json"));
        Assert.True(File.Exists(Path.Combine(ws.StorageRoot, "分区二", "Tool.lnk")));

        var restored = mover.RestoreItems(transferred.Layout, group2.Id, [pathInGroup2]);
        Assert.False(restored.HasIssues);
        Assert.True(File.Exists(lnk));
    }
}
