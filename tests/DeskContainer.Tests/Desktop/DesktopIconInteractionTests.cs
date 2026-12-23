using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopIconInteractionTests
{
    [Fact]
    public void TouchReleaseSeparatesTapHoldMotionAndCancellation()
    {
        var touch = new DesktopTouchGesture();
        var origin = new GridPoint(-200, 60);
        touch.Begin(1, origin, 100);
        Assert.Equal(DesktopTouchGesture.ReleaseAction.Select, touch.End(1, new(-195, 65), 144, 200));
        touch.Begin(2, origin, 200);
        Assert.Equal(DesktopTouchGesture.ReleaseAction.Context, touch.End(2, origin, 144, 850));
        touch.Begin(3, origin, 300);
        touch.Move(3, new(-170, 60), 144);
        Assert.Equal(DesktopTouchGesture.ReleaseAction.None, touch.End(3, origin, 144, 1000));
        touch.Begin(4, origin, 400);
        touch.Cancel(4);
        Assert.Equal(DesktopTouchGesture.ReleaseAction.None, touch.End(4, origin, 144, 500));
    }

    [Fact]
    public void HomeAndEndUseVisualOrderAndPreserveSelectionModifiers()
    {
        var selection = new DesktopSelection();
        selection.SetCells([new("last", new(40, 0, 40, 40)), new("first", new(0, 0, 40, 40)),
            new("middle", new(0, 40, 40, 40))]);
        selection.NavigateToEdge(last: false, control: false, shift: false);
        selection.NavigateToEdge(last: true, control: true, shift: false);
        Assert.Equal("last", selection.Focus);
        Assert.Equal(["first"], selection.Selected);
        selection.NavigateToEdge(last: true, control: false, shift: true);
        Assert.Equal(["first", "middle", "last"], selection.Selected);
    }

    [Fact]
    public void TypeSearchCyclesMatchesAndRefinesTheCurrentMatch()
    {
        var selection = new DesktopSelection();
        selection.SetCells([new("Apricot", new(0, 0, 40, 40)), new("Apple", new(0, 40, 40, 40)),
            new("Other", new(0, 80, 40, 40))]);
        Assert.True(selection.SelectByPrefix("a", cell => cell.Name, cycle: true));
        Assert.Equal("Apricot", selection.Focus);
        Assert.True(selection.SelectByPrefix("a", cell => cell.Name, cycle: true));
        Assert.Equal("Apple", selection.Focus);
        Assert.True(selection.SelectByPrefix("a", cell => cell.Name, cycle: true));
        Assert.Equal("Apricot", selection.Focus);
        Assert.True(selection.SelectByPrefix("APP", cell => cell.Name, cycle: false));
        Assert.False(selection.SelectByPrefix("missing", cell => cell.Name, cycle: false));
        Assert.Equal(["Apple"], selection.Selected);
    }

    [Fact]
    public void AutoArrangeFillsColumnsWithoutCoveringGroups()
    {
        var area = new LayoutRect(-120, 10, 120, 80);
        var group = new LayoutRect(-120, 10, 40, 45);
        var firstIcon = new LayoutRect(-80, 10, 40, 40);
        Assert.Equal(firstIcon, LooseIconGrid.FindFirstSlot(area, 40, 40, [group]));
        Assert.Equal(new LayoutRect(-80, 50, 40, 40), LooseIconGrid.FindFirstSlot(area, 40, 40, [group, firstIcon]));
        Assert.Null(LooseIconGrid.FindFirstSlot(area, 40, 40, [area]));
    }

    [Fact]
    public void DesktopViewOptionsRoundTripAndDefaultToTheOldBehavior()
    {
        using var workspace = new TestWorkspace();
        var store = workspace.LayoutStore;
        store.Save(new DesktopLayout());
        var oldLayout = store.Load();
        Assert.False(oldLayout.AutoArrangeLooseIcons);
        Assert.False(oldLayout.AlignLooseIconsConfigured);
        Assert.False(oldLayout.HideLooseIcons);

        oldLayout.AutoArrangeLooseIcons = true;
        oldLayout.AlignLooseIcons = true;
        oldLayout.AlignLooseIconsConfigured = true;
        oldLayout.LooseIconGridStateImported = true;
        oldLayout.HideLooseIcons = true;
        store.Save(oldLayout);
        var saved = store.Load();
        Assert.True(saved.AutoArrangeLooseIcons);
        Assert.True(saved.AlignLooseIcons);
        Assert.True(saved.AlignLooseIconsConfigured);
        Assert.True(saved.LooseIconGridStateImported);
        Assert.True(saved.HideLooseIcons);
    }

    [Fact]
    public void LayoutStoreSaveBytesWritesAtomicallyAndMaintainsBackup()
    {
        using var workspace = new TestWorkspace();
        var store = workspace.LayoutStore;
        var first = new DesktopLayout { AlignLooseIcons = true, AlignLooseIconsConfigured = true };
        store.SaveBytes(LayoutStore.SerializeBytes(first));
        string path = Path.Combine(workspace.DataDirectory, "layout.json");
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));

        var second = new DesktopLayout { AlignLooseIcons = true, AlignLooseIconsConfigured = true, HideLooseIcons = true };
        store.SaveBytes(LayoutStore.SerializeBytes(second));
        Assert.True(File.Exists(path + ".bak"));
        var reloaded = store.Load();
        Assert.True(reloaded.AlignLooseIcons);
        Assert.True(reloaded.AlignLooseIconsConfigured);
        Assert.True(reloaded.HideLooseIcons);
    }

    [Fact]
    public void SnapToGridFlagMatchesWindowsFolderFlags()
    {
        Assert.True(DesktopShellSession.HasSnapToGridFlag(0x40200224u));
        Assert.True(DesktopShellSession.HasSnapToGridFlag(0x40200225u));
        Assert.False(DesktopShellSession.HasSnapToGridFlag(0x40200220u));
        Assert.False(DesktopShellSession.HasSnapToGridFlag(0x00080000u));
    }

    [Fact]
    public void AlignedDropSnapsMidpointBetweenRowsToExactGridSlot()
    {
        var area = new LayoutRect(0, 0, 1920, 1040);
        LayoutRect[] occupied = [new(76, 412, 76, 103), new(76, 515, 76, 103)];
        var snapped = LooseIconGrid.FindSpace(area, new LayoutRect(166, 460, 76, 103), occupied, align: true);
        Assert.Equal(new LayoutRect(152, 412, 76, 103), snapped);
    }

    [Fact]
    public void DesktopIconFontMatchesIdenticalMetrics()
    {
        var first = new DesktopIconFont(96);
        var second = new DesktopIconFont(96);
        Assert.True(first.Matches(second));
    }

    [Fact]
    public void DesktopIconLoaderReusesImageListsAcrossItems()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var activation = new TestActivationContext();
                using var ole = new OleApartment();
                string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string explorer = Path.Combine(windowsDir, "explorer.exe");
                string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                using var loader = new DesktopShellItem.DesktopIconLoader(48, showShortcutArrow: false);
                using var first = loader.Load(explorer);
                var lists = loader.GetImageLists();
                Assert.NotEmpty(lists);
                using var second = loader.Load(notepad);
                Assert.Same(lists, loader.GetImageLists());
                Assert.False(first.IsInvalid);
                Assert.False(second.IsInvalid);
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void MultiSelectGridDropPreservesRelativeColumnAndRowFormation()
    {
        var area = new LayoutRect(0, 0, 400, 400);
        var anchorOrigin = new LayoutRect(0, 0, 100, 100);
        var secondOrigin = new LayoutRect(0, 100, 100, 100);
        var snappedAnchor = LooseIconGrid.FindSpace(area, new LayoutRect(115, 15, 100, 100), [], align: true);
        Assert.Equal(new LayoutRect(100, 0, 100, 100), snappedAnchor);

        var secondOriginPoint = LooseIconGrid.AlignedDropOrigin(snappedAnchor!.Value, anchorOrigin, secondOrigin, dpiRatio: 1.0);
        var secondSnapped = LooseIconGrid.FindSpace(area, new LayoutRect(secondOriginPoint.X, secondOriginPoint.Y, 100, 100),
            [snappedAnchor.Value], align: true);
        Assert.Equal(new LayoutRect(100, 100, 100, 100), secondSnapped);
    }

    [Fact]
    public void SpatialFocusAndRangeAnchorSurviveControlNavigationAndRename()
    {
        var selection = new DesktopSelection();
        selection.SetCells(
        [
            new("left", new(-100, 0, 40, 40)),
            new("below", new(-100, 50, 40, 40)),
            new("right", new(10, 0, 40, 40)),
        ]);
        selection.Point("left", false, false);
        selection.Navigate(1, 0, control: true, shift: false);
        Assert.Equal("right", selection.Focus);
        Assert.Equal("left", selection.Anchor);
        Assert.Equal(["left"], selection.Selected);

        selection.Point("right", false, true);
        Assert.Equal(["left", "below", "right"], selection.Selected);
        selection.Rename("right", "renamed");
        selection.SetCells([new("left", new(-100, 0, 40, 40)), new("renamed", new(10, 0, 40, 40))]);
        Assert.Equal("renamed", selection.Focus);
        Assert.Equal(["left", "renamed"], selection.Selected);
        selection.SetCells([new("left", new(-100, 0, 40, 40))]);
        Assert.Equal("left", selection.Focus);
    }

    [Fact]
    public void MarqueeOnlyInvalidatesIconsWhenSelectionOrFocusChanges()
    {
        var selection = new DesktopSelection();
        selection.SetCells([new("left", new(-40, 0, 30, 30)), new("right", new(5, 0, 30, 30))]);
        var baseline = new HashSet<string> { "left" };
        Assert.True(selection.Marquee(new(-50, 0, 52, 40), baseline, toggle: false));
        Assert.False(selection.Marquee(new(-50, 0, 54, 55), baseline, toggle: false));
        Assert.True(selection.Marquee(new(-50, 0, 60, 55), baseline, toggle: true));
        Assert.Equal(["right"], selection.Selected);
        Assert.False(selection.Marquee(new(-50, 0, 70, 55), baseline, toggle: true));
        Assert.True(selection.Marquee(new(-5, 0, 8, 55), baseline, toggle: true));
        Assert.Equal(["left"], selection.Selected);
        Assert.Equal("left", selection.Focus);
    }

    [Fact]
    public void ContextTargetKeepsMultiselectionAndMarqueeUsesTheSameCellBounds()
    {
        var selection = new DesktopSelection();
        selection.SetCells([new("first", new(-50, 0, 40, 40)), new("second", new(0, 0, 40, 40))]);
        selection.Marquee(new(-12, 5, 14, 10), new HashSet<string>(), toggle: false);
        Assert.Equal("second", selection.Focus);
        Assert.Equal("second", selection.Anchor);
        selection.ContextTarget("second");
        Assert.Equal(["first", "second"], selection.Selected);
        Assert.Equal("second", selection.Focus);
        selection.Marquee(new(-50, 0, 40, 40), selection.Selected.ToHashSet(), toggle: true);
        Assert.Equal(["second"], selection.Selected);
        Assert.Equal("second", selection.Focus);
        selection.ToggleFocus();
        Assert.Empty(selection.Selected);
        Assert.Equal("second", selection.Focus);
    }

    [Fact]
    public void RangeSelectionKeepsSlightlyMisalignedIconsInTheSameColumn()
    {
        var selection = new DesktopSelection();
        selection.SetCells(
        [
            new("top", new(-101, 0, 40, 40)),
            new("middle", new(-98, 50, 40, 40)),
            new("bottom", new(-102, 100, 40, 40)),
            new("right", new(-30, 0, 40, 40)),
        ]);
        selection.Point("top", false, false);
        selection.Point("right", false, true);
        Assert.Equal(["top", "middle", "bottom", "right"], selection.Selected);
    }

    [Theory]
    [InlineData(120u, 60, 93, 122)]
    [InlineData(144u, 72, 112, 146)]
    public void DesktopGridScalesNominalIconAndSpacingOnce(uint dpi, int size, int width, int height)
    {
        // Explorer reports a nominal 48-DIP icon and 93x122 physical spacing at 120 DPI.
        var geometry = LooseIconGrid.Measure(48, 93 * 96d / 120, 122 * 96d / 120, dpi, 19);
        Assert.Equal(new GroupGridLayout(size, width, height), geometry);
    }

    [Fact]
    public void GridReusesFreedCellAndDoesNotOverlapAvailableNeighbor()
    {
        var area = new LayoutRect(-120, 10, 120, 80);
        var origin = new LayoutRect(-120, 10, 40, 40);
        var neighbor = new LayoutRect(-120, 50, 40, 40);
        Assert.Equal(neighbor, LooseIconGrid.FindSpace(area, origin, [origin], align: true));
        Assert.Equal(origin, LooseIconGrid.FindSpace(area, origin, [neighbor], align: true));
        Assert.Null(LooseIconGrid.FindSpace(origin, origin, [origin], align: false));
    }

    [Fact]
    public void FreePlacementCanUseAnOffGridGapOnASecondaryMonitor()
    {
        var area = new LayoutRect(-120, 10, 105, 35);
        var pointerCell = new LayoutRect(-95, 10, 40, 35);
        LayoutRect[] occupied = [new(-120, 10, 33, 35), new(-47, 10, 32, 35)];

        Assert.Equal(new LayoutRect(-87, 10, 40, 35), LooseIconGrid.FindSpace(area, pointerCell, occupied, align: false));
        Assert.Null(LooseIconGrid.FindSpace(area, pointerCell, occupied, align: true));
    }

    [Theory]
    [InlineData(96u, 48, 17, 76, 103, 147)]
    [InlineData(144u, 72, 25, 114, 155, 221)]
    public void FreePlacementUsesTheVisibleGapBetweenDesktopIcons(uint dpi, int iconSize, int lineHeight,
        int width, int height, int distance)
    {
        var area = new LayoutRect(-500, 0, 500, 600);
        var left = new LayoutRect(-343, 196, width, height);
        var right = new LayoutRect(left.Left + distance, 196, width, height);
        var requested = new LayoutRect(left.Left + distance / 2, 196, width, height);
        var placement = new LooseIconPlacement(dpi, iconSize, lineHeight);
        List<LayoutRect> occupied = [placement.OccupiedBounds(left), placement.OccupiedBounds(right)];

        Assert.NotEqual(requested, LooseIconGrid.FindSpace(area, requested, [left, right], align: false));
        Assert.Equal(requested, placement.FindSpace(area, requested, occupied));
        Assert.All(occupied, other => Assert.False(other.Overlaps(placement.OccupiedBounds(requested))));
    }

    [Fact]
    public void IconDropUsesTheIconAndCaptionInsteadOfTheWholeCell()
    {
        var hit = new GroupItemGrid.IconHitArea(new(14, 2, 48, 48), new(22, 52, 32, 30));
        Assert.True(hit.Contains(new(35, 26)));
        Assert.True(hit.Contains(new(35, 65)));
        Assert.False(hit.Contains(new(3, 26)));
        Assert.False(hit.Contains(new(35, 90)));
    }

    [Theory]
    [InlineData(96u, 48, 76, 100)]
    [InlineData(120u, 60, 95, 125)]
    [InlineData(144u, 72, 114, 150)]
    [InlineData(192u, 96, 152, 200)]
    public void DesktopIconLayoutMatchesListViewMetricsWithoutChangingGroupLayout(uint dpi, int iconSize, int cellWidth, int cellHeight)
    {
        var cell = new DeskContainer.Windows.Win32.Rect(0, 0, cellWidth, cellHeight);
        var desktop = GroupItemGrid.IconLayoutStyle.Desktop;
        var desktopIcon = GroupItemGrid.IconBounds(cell, iconSize, desktop.TopOffset);
        Assert.Equal(2, desktopIcon.Top);
        Assert.Equal(iconSize + 6, cell.Top + iconSize + desktop.CaptionOffset);
        Assert.Equal(4, cell.Top + iconSize + desktop.CaptionOffset - desktopIcon.Bottom);
        Assert.Equal(0, desktop.CaptionSidePadding);
        Assert.Equal(2, desktop.BottomPadding);

        int Scale(int dip) => LayoutScale.ToPixels(dip, dpi);
        var group = GroupItemGrid.IconLayoutStyle.ForGroup(Scale);
        Assert.Equal(Scale(2), group.TopOffset);
        Assert.Equal(Scale(4), group.CaptionOffset);
        Assert.Equal(Scale(GroupItemGrid.CaptionSidePaddingDip), group.CaptionSidePadding);
        Assert.Equal(Scale(3), group.BottomPadding);
        Assert.Equal(Scale(2), GroupItemGrid.IconBounds(cell, iconSize, Scale).Top);
    }

    [Fact]
    public void LooseIconGridPreservesExplorerVerticalOriginOffset()
    {
        var area = new LayoutRect(0, 0, 1920, 1032);
        LayoutRect[] itemBounds =
        [
            new(0, 5, 76, 72),
            new(0, 105, 76, 72),
            new(152, 5, 76, 72),
            new(152, 105, 76, 89),
            new(0, 905, 76, 89),
            // Oversized container rect and a single off-grid outlier must not win over the grid mode.
            new(0, 0, 1920, 1032),
            new(304, 217, 76, 72),
        ];
        int originY = LooseIconGrid.MeasureOriginY(area, 100, itemBounds);
        Assert.Equal(5, originY);
        Assert.Equal(new LayoutRect(0, 5, 76, 100), LooseIconGrid.FindSpace(area, new(0, 0, 76, 100), [], align: true, originY));
        Assert.Equal(new LayoutRect(0, 105, 76, 100), LooseIconGrid.FindSpace(area, new(0, 100, 76, 100), [], align: true, originY));
        Assert.Equal(new LayoutRect(0, 905, 76, 100), LooseIconGrid.FindSpace(area, new(0, 900, 76, 100), [], align: true, originY));
        Assert.Equal(new LayoutRect(0, 5, 76, 100), LooseIconGrid.FindFirstSlot(area, 76, 100, [], originY));

        var shiftedArea = new LayoutRect(-2560, 48, 1920, 1032);
        Assert.Equal(5, LooseIconGrid.MeasureOriginY(shiftedArea, 100, [new(-2560, 53, 76, 72)]));
        Assert.Equal(0, LooseIconGrid.GridStartY(new(0, 0, 76, 103), 100, originY: 5) - 0);
    }

    [Fact]
    public void TitleChangesIgnoreOldDesktopModeSetting()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """{ "takeOverDesktopIcons": false }""");
        AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);

        Guid groupId = Guid.NewGuid();
        AppSettingsStore.Update(path, current => current.WithGroupTitle(groupId, "existing tab"));
        var reloaded = AppSettingsStore.LoadOrCreate(workspace.Root, out notice);
        Assert.Null(notice);
        Assert.DoesNotContain("takeOverDesktopIcons", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("existing tab", reloaded.Groups[groupId].Title);
    }
}
