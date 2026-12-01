using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class LegacyAndReferenceTests
{
    [Fact]
    public void LegacyV1Layout_WithoutMoveFields_LoadsWithDefaultOffAndCoexistsWithMovedItems()
    {
        using var ws = new TestWorkspace();
        string layoutPath = Path.Combine(ws.DataDirectory, "layout.json");
        Guid legacyGroupId = Guid.NewGuid();

        string legacyJson = $$"""
            {
              "schemaVersion": 1,
              "groups": [
                {
                  "id": "{{legacyGroupId}}",
                  "title": "常用工具",
                  "monitorId": "DISPLAY1",
                  "x": 100,
                  "y": 120,
                  "width": 420,
                  "height": 340,
                  "members": [
                    "C:\\Users\\Demo\\Desktop\\RefOnly.lnk",
                    "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"
                  ]
                }
              ]
            }
            """;
        File.WriteAllText(layoutPath, legacyJson);

        var loaded = ws.LayoutStore.Load();
        Assert.False(ws.LayoutStore.ReadOnly);
        Assert.Single(loaded.Groups);
        var group = loaded.Groups[0];
        Assert.False(group.MoveShortcutsOnDrop);
        Assert.Equal(GroupCornerStyle.Square, group.CornerStyle);
        Assert.Equal(string.Empty, group.FolderPath);
        Assert.Empty(group.MovedItems);
        Assert.Equal(2, group.Members.Count);

        string lnk = ws.CreateLnk(ws.UserDesktop, "MovedApp.lnk");
        group.MoveShortcutsOnDrop = true;
        group.CornerStyle = GroupCornerStyle.Rounded;
        ws.LayoutStore.Save(loaded);

        var mover = ws.CreateMover();
        var moveResult = mover.MoveIntoGroup(loaded, group.Id, [lnk]);
        Assert.False(moveResult.HasIssues);

        var reloaded = ws.LayoutStore.Load();
        var reloadedGroup = reloaded.Groups[0];
        Assert.True(reloadedGroup.MoveShortcutsOnDrop);
        Assert.Equal(GroupCornerStyle.Rounded, reloadedGroup.CornerStyle);
        Assert.Equal(Path.Combine(ws.StorageRoot, "常用工具"), reloadedGroup.FolderPath);
        Assert.Equal(3, reloadedGroup.Members.Count);
        Assert.Single(reloadedGroup.MovedItems);
        Assert.False(reloadedGroup.IsMovedItem(@"C:\Users\Demo\Desktop\RefOnly.lnk"));
        Assert.True(reloadedGroup.IsMovedItem(moveResult.Items[0].ActualPath!));
    }

    [Fact]
    public void EnsureGroupFolder_CreatesReadableZoneFoldersAndHandlesTitleConflicts()
    {
        using var ws = new TestWorkspace();
        var layout = new DesktopLayout();
        var group1 = new DesktopGroup { Id = Guid.NewGuid(), Title = "工作:文档", MoveShortcutsOnDrop = true };
        var group2 = new DesktopGroup { Id = Guid.NewGuid(), Title = "工作:文档", MoveShortcutsOnDrop = true };
        layout.Groups.Add(group1);
        layout.Groups.Add(group2);

        var mover = ws.CreateMover();
        string folder1 = mover.EnsureGroupFolder(group1, layout);
        string folder2 = mover.EnsureGroupFolder(group2, layout);

        Assert.Equal(Path.Combine(ws.StorageRoot, "工作_文档"), folder1);
        Assert.Equal(Path.Combine(ws.StorageRoot, "工作_文档 (2)"), folder2);
        Assert.True(Directory.Exists(folder1));
        Assert.True(Directory.Exists(folder2));
    }

    [Fact]
    public void LayoutAndJournalStores_RecoverFromBackupAndProtectNewerSchema()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);
        group.Title = "已更新";
        ws.LayoutStore.Save(layout);

        string layoutPath = Path.Combine(ws.DataDirectory, "layout.json");
        File.WriteAllText(layoutPath, "{ broken json");
        var recoveredLayout = ws.LayoutStore.Load();
        Assert.False(ws.LayoutStore.ReadOnly);
        Assert.Single(recoveredLayout.Groups);

        File.WriteAllText(layoutPath, """{ "schemaVersion": 2, "groups": [] }""");
        var futureStore = new LayoutStore(ws.DataDirectory);
        futureStore.Load();
        Assert.True(futureStore.ReadOnly);
        Assert.Contains("更新版本", futureStore.Notice);

        var journal = new MoveJournal { Entries = [new MoveJournalEntry { SourcePath = "a", TargetPath = "b", OriginalPath = "a" }] };
        ws.JournalStore.Save(journal);
        ws.JournalStore.Save(journal);
        File.WriteAllText(ws.JournalStore.FilePath, "{ broken");
        var recoveredJournal = ws.JournalStore.Load();
        Assert.False(ws.JournalStore.ReadOnly);
        Assert.Single(recoveredJournal.Entries);

        File.WriteAllText(ws.JournalStore.FilePath, """{ "schemaVersion": 2, "entries": [] }""");
        var futureJournalStore = new MoveJournalStore(ws.DataDirectory);
        futureJournalStore.Load();
        Assert.True(futureJournalStore.ReadOnly);
    }

    [Fact]
    public void DropEffectPolicy_PreventsSourceDeletionInMoveMode()
    {
        uint explorerAllowed = DropEffectPolicy.Copy | DropEffectPolicy.Move | DropEffectPolicy.Link;

        Assert.Equal(DropEffectPolicy.Link, DropEffectPolicy.HoverEffect(explorerAllowed, moveMode: false));
        Assert.Equal(DropEffectPolicy.Link, DropEffectPolicy.DropResultEffect(explorerAllowed, moveMode: false));

        Assert.Equal(DropEffectPolicy.Move, DropEffectPolicy.HoverEffect(explorerAllowed, moveMode: true));
        Assert.Equal(DropEffectPolicy.None, DropEffectPolicy.DropResultEffect(explorerAllowed, moveMode: true));
    }
}
