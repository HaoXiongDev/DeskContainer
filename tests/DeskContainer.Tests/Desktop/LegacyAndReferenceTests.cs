using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class LegacyAndReferenceTests
{
    [Fact]
    public void LegacyV1Layout_WithoutMoveFields_LoadsAndSavesDesktopReferences()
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

        group.CornerStyle = GroupCornerStyle.Rounded;
        ws.LayoutStore.Save(loaded);

        var reloadedGroup = ws.LayoutStore.Load().Groups.Single();
        Assert.Equal(GroupCornerStyle.Rounded, reloadedGroup.CornerStyle);
        Assert.Equal(group.Members, DesktopTakeoverLayout.ReferenceMembers(reloadedGroup));
    }

    [Fact]
    public void LayoutStore_RecoversFromBackupAndProtectsNewerSchema()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group);
        ws.LayoutStore.Save(layout);
        group.Title = "已更新";
        ws.LayoutStore.Save(layout);

        string layoutPath = Path.Combine(ws.DataDirectory, "layout.json");
        File.WriteAllText(layoutPath, "{ broken json");
        var recoveredLayout = ws.LayoutStore.Load();
        Assert.False(ws.LayoutStore.ReadOnly);
        Assert.Single(recoveredLayout.Groups);

        File.WriteAllText(layoutPath, $$"""{ "schemaVersion": {{DesktopLayout.CurrentSchemaVersion + 1}}, "groups": [] }""");
        var futureStore = new LayoutStore(ws.DataDirectory);
        futureStore.Load();
        Assert.True(futureStore.ReadOnly);
        Assert.Contains("更新版本", futureStore.Notice);
    }

    [Fact]
    public void DropEffectPolicy_NeverReturnsMoveForGroupReferences()
    {
        uint explorerAllowed = DropEffectPolicy.Copy | DropEffectPolicy.Move | DropEffectPolicy.Link;

        Assert.Equal(DropEffectPolicy.Link, DropEffectPolicy.Effect(explorerAllowed));
        Assert.Equal(DropEffectPolicy.Copy, DropEffectPolicy.Effect(DropEffectPolicy.Copy | DropEffectPolicy.Move));
        Assert.Equal(DropEffectPolicy.None, DropEffectPolicy.Effect(DropEffectPolicy.Move));
    }
}
