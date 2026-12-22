using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DisplayLayoutMemoryTests
{
    private static readonly LayoutMonitor Main = new("main", new(0, 0, 1920, 1040), 96, true)
        { Bounds = new(0, 0, 1920, 1080) };
    private static readonly LayoutMonitor Left = new("left", new(-2560, 0, 2560, 1400), 144, false)
        { Bounds = new(-2560, 0, 2560, 1440) };

    private static bool Switch(DesktopLayout layout, params LayoutMonitor[] monitors) =>
        DisplayLayoutMemory.Activate(layout, monitors, (_, m) =>
            new(LayoutScale.ToPixels(140, m.Dpi), LayoutScale.ToPixels(100, m.Dpi)), true, 6);

    [Fact]
    public void ResolutionAndDpiKeepIndependentEditsAcrossRestart()
    {
        using var workspace = new TestWorkspace();
        var store = workspace.LayoutStore;
        var layout = new DesktopLayout { Groups = [new() { MonitorId = "main", X = 1450, Y = 20 }] };
        store.Save(layout);
        layout = store.Load();
        var small = new LayoutMonitor("main", new(0, 0, 1280, 720), 96, true);
        var scaled = Main with { Dpi = 144 };
        Assert.True(Switch(layout, Main));
        var group = layout.Groups.Single();
        Assert.True(Switch(layout, small));
        Assert.True(group.X + group.Width <= 1280);
        group.X = 14;
        group.Width = 260;
        group.IsCollapsed = true;
        Switch(layout, scaled);
        group.X = 81.5;
        group.Title = "共享名称";
        group.IsCollapsed = false;
        store.Save(layout);

        layout = new LayoutStore(workspace.DataDirectory).Load();
        group = layout.Groups.Single();
        Switch(layout, Main);
        Assert.Equal(1450, group.X);
        Assert.Equal(420, group.Width);
        Assert.Equal("共享名称", group.Title);
        Switch(layout, small);
        Assert.Equal(14, group.X);
        Assert.Equal(260, group.Width);
        Assert.True(group.IsCollapsed);
        Switch(layout, scaled);
        Assert.Equal(81.5, group.X);
        Assert.False(group.IsCollapsed);
        Assert.Equal(2, layout.DisplayMemory!.Profiles.Count);
    }

    [Fact]
    public void ReconnectRestoresSecondaryWithoutResurrectingDeletedGroups()
    {
        var group = new DesktopGroup { MonitorId = Left.Id, X = 200, Y = 120 };
        var layout = new DesktopLayout { Groups = [group, new() { MonitorId = Main.Id }] };
        Switch(layout, Left, Main);
        Assert.False(Switch(layout, Main with { WorkArea = new(0, 30, 1920, 1050) }, Left));
        Switch(layout, Main);
        Assert.Equal(Main.Id, group.MonitorId);
        group.X = 800;
        layout.Groups.RemoveAt(1);
        var added = new DesktopGroup { MonitorId = Main.Id, X = 45 };
        layout.Groups.Add(added);
        Switch(layout, Main, Left);
        Assert.Equal(Left.Id, group.MonitorId);
        Assert.Equal(200, group.X);
        Assert.Equal(120, group.Y);
        Assert.Equal(2, layout.Groups.Count);
        Assert.Equal(45, added.X);
        Switch(layout, Main);
        Assert.Equal(800, group.X);
    }

    [Fact]
    public void RestoredWindowsHavePriorityOverNewGroupsAndTabsStayShared()
    {
        var original = new DesktopGroup { MonitorId = Main.Id, X = 100, Y = 100 };
        var layout = new DesktopLayout { Groups = [original] };
        Switch(layout, Main);
        Switch(layout, Main, Left);
        original.X = 800;
        var tab = new DesktopGroup();
        layout.Groups.Add(tab);
        Assert.True(GroupTabs.Merge(layout, tab.Id, original.Id));
        var added = new DesktopGroup { MonitorId = Main.Id, X = 100, Y = 100 };
        layout.Groups.Insert(0, added);
        Switch(layout, Main);
        Assert.Equal(100, original.X);
        Assert.Equal(tab.Id, GroupTabs.Windows(layout).Single(w => w.Anchor == original).Active.Id);
        Assert.False(GroupPlacement.RestoreBounds(original, Main, new(140, 100))
            .Overlaps(GroupPlacement.RestoreBounds(added, Main, new(140, 100))));
    }

    [Fact]
    public void TopologyAndSecondaryDpiArePartOfIdentity()
    {
        var layout = new DesktopLayout { Groups = [new() { MonitorId = Main.Id, X = 35 }] };
        Switch(layout, Main, Left);
        Assert.True(Switch(layout, Main, Left with { Dpi = 120 }));
        layout.Groups[0].X = 50;
        Assert.True(Switch(layout, Main, Left with { Bounds = new(1920, 0, 2560, 1440), WorkArea = new(1920, 0, 2560, 1400) }));
        layout.Groups[0].X = 70;
        Switch(layout, Left, Main);
        Assert.Equal(35, layout.Groups[0].X);
    }

    [Fact]
    public async Task LockedFileRetriesAndInvalidProfileRecoversFromBackup()
    {
        using var workspace = new TestWorkspace();
        var layout = new DesktopLayout { Groups = [new() { MonitorId = Main.Id }] };
        Switch(layout, Main);
        var store = workspace.LayoutStore;
        store.Save(layout);
        Switch(layout, Left, Main);
        string path = Path.Combine(workspace.DataDirectory, "layout.json");
        var payload = LayoutStore.SerializeBytes(layout);
        Task pending;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            pending = Task.Run(() => store.SaveBytesWithRetry(payload));
            await Task.Delay(150);
        }
        await pending;
        Assert.Single(store.Load().DisplayMemory!.Profiles);
        layout.DisplayMemory!.Active = [];
        File.WriteAllBytes(path, LayoutStore.SerializeBytes(layout));
        Assert.Empty(store.Load().DisplayMemory!.Profiles);
        Assert.False(store.ReadOnly);
    }

    [Fact]
    public void LiveDisplaysRoundTripWithFullPixelBounds()
    {
        var monitors = DesktopCoordinates.GetMonitors().Select(LayoutCoordinates.ToLayout).ToArray();
        Assert.True(DisplayLayoutMemory.ValidMonitors(monitors));
        var layout = new DesktopLayout();
        Switch(layout, monitors);
        Assert.False(Switch(LayoutStore.Copy(layout), monitors));
    }
}
