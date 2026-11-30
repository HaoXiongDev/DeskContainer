using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class MoveEligibilityTests
{
    [Fact]
    public void KnownFolder_ResolvesCurrentUserDesktopDirectory()
    {
        string userDesktop = DesktopStorage.GetUserDesktopPath();
        Assert.True(Path.IsPathFullyQualified(userDesktop));
        Assert.True(Directory.Exists(userDesktop));
    }

    [Fact]
    public void MoveIntoGroup_SupportsFilesShortcutsAndNestedFolders_RecyclingOriginals()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string lnk = ws.CreateLnk(ws.UserDesktop, "Notepad.lnk", arguments: "readme.txt");
        string url = ws.CreateUrl(ws.UserDesktop, "Example.url", "https://example.org/");
        string doc = Path.Combine(ws.UserDesktop, "Notes.txt");
        File.WriteAllText(doc, "user notes");
        string folder = ws.CreateSampleFolder(ws.UserDesktop, "ProjectFiles", "v1");

        var mover = ws.CreateMover();
        var result = mover.MoveIntoGroup(layout, group.Id, [lnk, url, doc, folder]);

        Assert.False(result.HasIssues);
        Assert.False(File.Exists(lnk));
        Assert.False(File.Exists(url));
        Assert.False(File.Exists(doc));
        Assert.False(Directory.Exists(folder));

        // Originals were moved to Recycle Bin (never hard-deleted).
        Assert.Equal(4, ws.Environment.RecycledItems.Count);
        Assert.All(ws.Environment.RecycledItems, recycled =>
            Assert.True(File.Exists(recycled.RecycledCopy) || Directory.Exists(recycled.RecycledCopy)));

        string zoneFolder = Path.Combine(ws.StorageRoot, "测试分组");
        string movedLnk = Path.Combine(zoneFolder, "Notepad.lnk");
        string movedUrl = Path.Combine(zoneFolder, "Example.url");
        string movedDoc = Path.Combine(zoneFolder, "Notes.txt");
        string movedFolder = Path.Combine(zoneFolder, "ProjectFiles");
        Assert.True(File.Exists(movedLnk));
        Assert.True(File.Exists(movedUrl));
        Assert.Equal("user notes", File.ReadAllText(movedDoc));
        Assert.True(Directory.Exists(Path.Combine(movedFolder, "EmptySub")));
        Assert.Equal("{\"tag\":\"v1\"}", File.ReadAllText(Path.Combine(movedFolder, "Nested", "data.json")));

        Assert.Single(ws.Environment.ShellNotifications, n => n.Source == folder && n.Target == movedFolder && n.IsDirectory);

        Exception? staException = null;
        string? displayName = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var ole = new OleApartment();
                using var visual = DesktopShellItem.LoadVisual(movedLnk);
                displayName = visual.DisplayName;
                Assert.NotEqual(0, visual.Icon);
            }
            catch (Exception ex) { staException = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staException);
        Assert.False(string.IsNullOrWhiteSpace(displayName));
    }

    [Fact]
    public void MoveIntoGroup_SucceedsAcrossVolumes_AndRejectsIneligibleItems()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string validFile = ws.CreateLnk(ws.UserDesktop, "Valid.lnk");
        string publicLnk = ws.CreateLnk(ws.PublicDesktop, "PublicApp.lnk");
        string subDir = Path.Combine(ws.UserDesktop, "SubFolder");
        string nestedLnk = ws.CreateLnk(subDir, "Nested.lnk");
        string virtualItem = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        string reparseFile = ws.CreateLnk(ws.UserDesktop, "CloudPlaceholder.lnk");
        ws.Environment.ReparsePaths.Add(reparseFile);

        string folderWithReparse = ws.CreateSampleFolder(ws.UserDesktop, "FolderWithLink");
        string innerLink = Path.Combine(folderWithReparse, "Nested", "data.json");
        ws.Environment.ReparsePaths.Add(innerLink);

        // Cross-volume copy+verify+recycle is supported!
        ws.Environment.SameVolume = false;

        var mover = ws.CreateMover();
        var result = mover.MoveIntoGroup(layout, group.Id,
            [validFile, publicLnk, nestedLnk, virtualItem, reparseFile, folderWithReparse]);

        Assert.True(result.HasIssues);
        Assert.Equal(MoveItemOutcome.Succeeded, result.Items[0].Outcome);
        Assert.All(result.Items.Skip(1), item =>
        {
            Assert.Equal(MoveItemOutcome.Rejected, item.Outcome);
            Assert.False(string.IsNullOrWhiteSpace(item.Reason));
        });

        Assert.False(File.Exists(validFile));
        Assert.True(File.Exists(publicLnk));
        Assert.True(File.Exists(nestedLnk));
        Assert.True(File.Exists(reparseFile));
        Assert.True(Directory.Exists(folderWithReparse));

        var saved = ws.LayoutStore.Load();
        Assert.Single(saved.Groups[0].Members);
        Assert.Single(saved.Groups[0].MovedItems);
    }

    [Fact]
    public void MoveIntoGroup_RejectsSyncedDesktopAndNetworkPaths()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string lnk = ws.CreateLnk(ws.UserDesktop, "App.lnk");
        var mover = ws.CreateMover();

        ws.Environment.SyncedReason = "桌面位于 OneDrive 同步目录";
        var syncedResult = mover.MoveIntoGroup(layout, group.Id, [lnk]);
        Assert.Equal(MoveItemOutcome.Rejected, syncedResult.Items[0].Outcome);
        Assert.Contains("OneDrive", syncedResult.Items[0].Reason);
        Assert.True(File.Exists(lnk));

        ws.Environment.SyncedReason = null;
        var networkResult = mover.MoveIntoGroup(layout, group.Id, [@"\\server\share\Desktop\Remote.lnk"]);
        Assert.Equal(MoveItemOutcome.Rejected, networkResult.Items[0].Outcome);
    }

    [Fact]
    public void SystemDesktopIcons_AreCompletelyBlocked_InFilterAndMover()
    {
        using var ws = new TestWorkspace();
        Directory.CreateDirectory(ws.Environment.UserProfile);
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string thisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        string recycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        string userFiles = ws.Environment.UserProfile;
        string regularLnk = ws.CreateLnk(ws.UserDesktop, "Normal.lnk");

        string[] filtered = GroupStoragePaths.FilterOutSystemDesktopIcons(
            [thisPc, recycleBin, userFiles, regularLnk],
            ws.Environment.UserProfile,
            out int blockedCount);

        Assert.Equal(3, blockedCount);
        Assert.Single(filtered);
        Assert.Equal(regularLnk, filtered[0]);
        Assert.True(GroupStoragePaths.IsSystemDesktopIcon(thisPc, ws.Environment.UserProfile));
        Assert.True(GroupStoragePaths.IsSystemDesktopIcon(userFiles, ws.Environment.UserProfile));
        Assert.False(GroupStoragePaths.IsSystemDesktopIcon(regularLnk, ws.Environment.UserProfile));

        var mover = ws.CreateMover();
        var result = mover.MoveIntoGroup(layout, group.Id, [thisPc, recycleBin, userFiles]);
        Assert.True(result.HasIssues);
        Assert.All(result.Items, item =>
        {
            Assert.Equal(MoveItemOutcome.Rejected, item.Outcome);
            Assert.Contains("系统图标", item.Reason);
        });
        Assert.Empty(result.Layout.Groups[0].Members);
        Assert.Empty(result.Layout.Groups[0].MovedItems);
    }
}
