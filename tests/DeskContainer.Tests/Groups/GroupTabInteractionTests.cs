using System.Runtime.InteropServices;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed partial class GroupTabInteractionTests
{
    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static partial nuint GetClassLongPtr(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRgn(nint window, nint region);

    [LibraryImport("gdi32.dll")]
    private static unsafe partial int GetRgnBox(nint region, Win32.Rect* bounds);

    [Fact]
    public async Task NativeWindowRoutesTitleDragTabClickDetachAndRename()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var activation = new TestActivationContext();
                ExerciseWindow();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static void VerifyApplicationHotspot(DesktopIconFont font)
    {
        var grid = new GroupItemGrid(_ => null, GroupItemGrid.Metrics.Create(48, 96, font));
        Win32.Rect client = new(0, 0, 400, 240);
        string[] names = ["A.lnk", "long application name.EXE", "C.txt"];
        var viewport = grid.Viewport(client, names.Length, x => x);
        using var canvas = new CompositionCanvas();
        canvas.Draw(client.Width, client.Height, ink => grid.Paint(ink, client, names, x => x, 40, null, 96));
        (string? Application, string? Before) Drop(int index, int x, int y)
        {
            var cell = viewport.CellBounds(index);
            return grid.DropAt(new(cell.Left + x, cell.Top + y), client, names, value => value);
        }

        const int inset = 11; // 15% of the 76-pixel cell at 96 DPI.
        int width = viewport.CellWidth;
        Assert.Null(Drop(0, inset - 1, 24).Application);
        Assert.Equal(names[0], Drop(0, inset - 1, 24).Before);
        Assert.Equal(names[0], Drop(0, inset, 0).Application);
        Assert.Equal(names[0], Drop(0, width - inset - 1, 54 + font.LineHeight).Application);
        Assert.Null(Drop(0, width - inset, 52).Application);
        Assert.Equal(names[1], Drop(0, width - inset, 52).Before);
        Assert.Null(Drop(0, inset, -1).Application);
        Assert.Null(Drop(0, inset, 55 + font.LineHeight).Application);
        Assert.Equal(names[1], Drop(1, inset, 55 + font.LineHeight).Application);
        Assert.Null(Drop(2, width / 2, 24).Application);
    }

    private static void VerifyViewportAlpha()
    {
        using var canvas = new CompositionCanvas();
        canvas.Draw(16, 80, ink =>
        {
            ink.DrawClipped(new(2, 4, 12, 72), 1, 1, () => ink.Fill(new(0, 0, 16, 80), 0xFFFFFFFF));
        });
        var pixels = canvas.CopyPixels();
        int Alpha(int x, int y) => pixels[(y * 16 + x) * 4 + 3];
        Assert.Equal(0, Alpha(8, 3));
        Assert.Equal(0, Alpha(1, 40));
        Assert.InRange(Alpha(8, 4), 0, 12);
        Assert.Equal(255, Alpha(8, 30));
        Assert.InRange(Alpha(8, 64), 110, 140);
        Assert.InRange(Alpha(8, 75), 0, 8);
        Assert.Equal(0, Alpha(8, 76));
    }

    private static void VerifyIconsAtMultipleOffsets()
    {
        const int size = 32;
        const int stride = size * 4;
        const int byteCount = stride * size;
        using var icon = DesktopShellItem.LoadDesktopVisual(Environment.SystemDirectory, size);
        using var canvas = new CompositionCanvas();
        canvas.Draw(192, 128, ink =>
        {
            ink.DrawIcon(icon, new(4, 4, size, size));
            ink.DrawIcon(icon, new(97, 73, size, size));
        });

        var pixels = canvas.CopyPixels();
        var first = ReadIcon(4, 4);
        Assert.Contains(Enumerable.Range(0, size * size), pixel => first[pixel * 4 + 3] > 0);
        Assert.Equal(first, ReadIcon(97, 73));

        byte[] ReadIcon(int x, int y)
        {
            var result = new byte[byteCount];
            for (int row = 0; row < size; row++)
            {
                pixels.AsSpan(((y + row) * 192 + x) * 4, stride).CopyTo(result.AsSpan(row * stride, stride));
            }
            return result;
        }
    }

    private static void ExerciseWindow()
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var ole = new OleApartment();
        var font = new DesktopIconFont(96);
        var actions = new WindowActions(font) { ClientAnimationsEnabled = false };
        var source = new DesktopGroup { Title = "截图" };
        var secondTab = new DesktopGroup { Title = "临时文件" };
        var destination = new DesktopGroup { Title = "项目资料" };
        using var first = new GroupWindow(actions, 0, new(source, [source, secondTab], source), new(0, 0, 530, 260), new(), true);
        using var second = new GroupWindow(actions, 0, new(destination, [destination], destination),
            new(180, 190, 530, 260), new(), true);
        Assert.NotEqual((nuint)0, GetClassLongPtr(first.Handle, -26) & 0x0008); // GCL_STYLE / CS_DBLCLKS
        VerifyIconsAtMultipleOffsets();
        VerifyApplicationHotspot(font);
        VerifyViewportAlpha();
        VerifyFirstCaptionLineIsVisible();
        VerifyDisplayRefresh(first);
        actions.Target = second;
        int Scale(int value) => LayoutScale.ToPixels(value, Math.Max(96u, Win32.GetDpiForWindow(first.Handle)));
        var grab = new Win32.Point(Scale(20), Scale(20));
        var original = first.Bounds;
        var target = second.Bounds;
        // Dragged down from above: the window already overlaps the target by far more than the merge
        // threshold, but the pointer has not entered it yet, so it must keep its size and stay separate.
        var overlapOnly = new Win32.Point(target.Left - Scale(60) - original.Left, target.Top + Scale(100) - original.Top);
        Mouse(first, 0x0201, grab);
        Assert.Equal((first, false), Assert.Single(actions.Presses));
        Mouse(first, 0x0200, overlapOnly);
        Assert.True(GroupTabs.MergeOverlap(first.RestingBounds.ToLayout(), second.RestingBounds.ToLayout()) >
            GroupTabs.MergeThreshold);
        Assert.Null(first.CurrentMergeTarget);
        Assert.Equal(original.Width, first.Bounds.Width);
        Assert.Equal(original.Height, first.Bounds.Height);
        Mouse(first, 0x0202, grab);
        Assert.Null(actions.MergedInto);
        Assert.Null(first.CurrentMergeTarget);
        first.SetBounds(original);

        // The same drag merges once the pointer is inside the target.
        var move = new Win32.Point(target.Left + Scale(90) - original.Left, target.Top + Scale(90) - original.Top);
        Mouse(first, 0x0201, grab);
        Mouse(first, 0x0200, move);
        var droppedBounds = first.Bounds;
        Assert.NotEqual(original, droppedBounds);
        Mouse(first, 0x0202, grab);
        Assert.Same(second, actions.MergedInto);
        Assert.Equal(droppedBounds, actions.BoundsAtMerge);
        Assert.Equal(droppedBounds, first.Bounds);

        first.SetBounds(original);

        // A press can be swallowed by another window or process that holds the mouse capture. The host then
        // starts the same gesture from the hook's screen point, which must drag and route merging the same way.
        var hookedPress = new Win32.Point(original.Left + grab.X, original.Top + grab.Y);
        first.BeginManipulationAtScreen(hookedPress);
        Assert.True(first.IsManipulating);
        Mouse(first, 0x0200, move);
        Assert.Equal(droppedBounds, first.Bounds);
        Assert.Same(second, first.CurrentMergeTarget);
        Mouse(first, 0x0202, grab);
        Assert.Equal(droppedBounds, actions.BoundsAtMerge);
        Assert.False(first.IsManipulating);

        first.SetBounds(original);
        actions.AcceptMerge = false;
        Mouse(first, 0x0201, grab);
        Mouse(first, 0x0200, move);
        Mouse(first, 0x0202, grab);
        Assert.Null(actions.MergedInto);
        Assert.Equal(droppedBounds, actions.BoundsAtMerge);
        Assert.Equal(original, first.Bounds);

        first.UpdateLayout(new(source, [source, destination], source));
        uint dpi = Math.Max(96u, Win32.GetDpiForWindow(first.Handle));
        var strip = GroupTabStrip.Measure(first.Bounds.Width, 2, 0, dpi);
        var tab = strip.BoundsFor(1, Scale(7), Scale(30)).Center.ToWin32();
        Mouse(first, 0x0201, tab);
        Mouse(first, 0x0202, tab);
        Assert.Equal(destination.Id, actions.Selected);

        var outside = new Win32.Point(first.Bounds.Width + Scale(30), tab.Y);
        Mouse(first, 0x0201, tab);
        Mouse(first, 0x0200, outside);
        Mouse(first, 0x0202, outside);
        Assert.Equal(destination.Id, actions.Detached);

        var body = new Win32.Point(target.Left + target.Width / 2 - original.Left,
            target.Top + target.Height / 2 - original.Top);
        Mouse(first, 0x0201, tab);
        Mouse(first, 0x0200, body);
        Assert.Same(second, first.CurrentMergeTarget);
        Mouse(first, 0x0200, outside);
        Assert.Null(first.CurrentMergeTarget);
        Mouse(first, 0x0200, body);
        Mouse(first, 0x0202, body);
        Assert.Same(second, actions.MergedInto);
        Assert.Null(first.CurrentMergeTarget);

        Mouse(first, 0x0203, tab);
        Mouse(second, 0x0203, grab);
        Mouse(first, 0x0203, new(Scale(20), Scale(65)));
        Assert.Equal([destination.Id, destination.Id], actions.Renamed);
        Assert.Equal(2, actions.RenameAnchors.Count);
        Assert.True(actions.RenameAnchors[0].Width > 0 && actions.RenameAnchors[0].Height > 0);
        Assert.Equal(second.Bounds.Left, actions.RenameAnchors[1].Left);
        Assert.Equal(second.Bounds.Top, actions.RenameAnchors[1].Top);

        actions.ClientAnimationsEnabled = true;
        second.ConfigureCollapse(true, CollapseAnimationSpeed.Moderate);
        // WM_NCHITTEST must follow the same corner radius as the visible card, even with collapse enabled.
        nint corner = (second.Bounds.Top << 16) | (second.Bounds.Left & 0xffff);
        foreach (var style in new[] { GroupCornerStyle.Square, GroupCornerStyle.Small, GroupCornerStyle.Square })
        {
            second.SetAppearance(new() { CornerStyle = style }, true);
            Win32.SendMessage(second.Handle, 0x000F, 0, 0); // Paint the hidden test window.
            Assert.Equal(style == GroupCornerStyle.Square ? 1 : -1, Win32.SendMessage(second.Handle, 0x0084, 0, corner));
        }
        var blankHeader = new Win32.Point(Scale(220), Scale(20));
        Mouse(second, 0x0201, blankHeader);
        Mouse(second, 0x0202, blankHeader);
        Assert.Empty(actions.CollapseChanges);

        Mouse(second, 0x0203, blankHeader);
        Assert.True(second.IsCollapsed);
        long midpoint = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 15;
        Assert.True(second.AdvanceAnimation(midpoint));
        var midway = second.Bounds;
        Assert.InRange(midway.Height, Scale(GroupGridLayout.HeaderHeight) + 1, target.Height - 1);
        Assert.Equal(target.Width, midway.Width);
        VerifyPresentedRegion(second);
        Mouse(second, 0x0203, blankHeader);
        Assert.Equal(midway, second.Bounds);
        second.AdvanceAnimation(midpoint + System.Diagnostics.Stopwatch.Frequency);
        Assert.Equal(target, second.Bounds);
        Assert.False(second.IsCollapsed);
        Assert.False(second.IsTemporaryExpanded);
        Assert.Equal([true, false], actions.CollapseChanges);

        Mouse(second, 0x0203, grab);
        Assert.Equal([destination.Id, destination.Id, destination.Id], actions.Renamed);
        second.ConfigureCollapse(false, CollapseAnimationSpeed.Fast);
        Mouse(second, 0x0203, blankHeader);
        Assert.Equal([true, false], actions.CollapseChanges);
        VerifyInterruptedTabMotion(first, source, destination);
        ExerciseRepeatedMergeHoverCycles(font);
        VerifyResizeHandoff(font);
        VerifyAdaptiveDisplayRefresh(font);
    }

    private static void VerifyAdaptiveDisplayRefresh(DesktopIconFont font)
    {
        var actions = new WindowActions(font) { ClientAnimationsEnabled = false };
        var left = new DesktopGroup { X = 40, Y = 200, Width = 420, Height = 200, Members = ["a.txt"] };
        var right = new DesktopGroup { X = 466, Y = 200, Width = 300, Height = 200, Members = ["b.txt"] };
        var tab = new DesktopGroup { Title = "第二页" };
        var large = new LayoutMonitor("main", new(0, 0, 780, 410), 96, true);
        var small = large with { WorkArea = new(0, 0, 540, 320) };
        using var first = new GroupWindow(actions, 0, new(left, [left, tab], left), new(40, 200, 420, 200), new(), true);
        using var second = new GroupWindow(actions, 0, new(right, [right], right), new(466, 200, 300, 200), new(), true);
        GroupPlacementInput[] inputs = [new(left, large, new(140, 140)), new(right, large, new(140, 140))];
        foreach (var display in new[] { large, small, large })
        {
            var plan = AdaptiveGroupLayout.Arrange(inputs, display, true, 6);
            foreach (var window in new[] { first, second })
            {
                window.RefreshDisplay(plan[window.Anchor.Id].ToWin32(), display.Dpi);
                Win32.ShowWindow(window.Handle, 4);
                PumpUntilRendered(window);
                Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var rect));
                Assert.Equal(plan[window.Anchor.Id], rect.ToLayout());
                VerifyPresentedRegion(window);
            }
            Assert.Equal(6, second.Bounds.Left - first.Bounds.Right);
            Assert.True(second.Bounds.Right <= display.WorkArea.Right);
        }
        Assert.Equal(new Win32.Rect(40, 200, 420, 200), first.Bounds);
        Assert.Equal(new Win32.Rect(466, 200, 300, 200), second.Bounds);
    }

    private static void VerifyResizeHandoff(DesktopIconFont font)
    {
        var actions = new WindowActions(font) { ClientAnimationsEnabled = false };
        var group = new DesktopGroup { Title = "分组 1", Members = ["a.txt", "b.txt"] };
        var original = new Win32.Rect(800, 250, 400, 250);
        var appearance = new GroupAppearanceSettings { BackgroundTransparency = 40, CornerStyle = GroupCornerStyle.Rounded };
        using var window = new GroupWindow(actions, 0, new(group, [group], group), original, appearance, false);
        window.SetBounds(original);
        Win32.ShowWindow(window.Handle, 4); // SW_SHOWNOACTIVATE
        PumpUntilRendered(window);

        var origin = new Win32.Point(original.Left + 2, original.Bottom - 2);
        window.BeginManipulationAtScreen(origin);
        Assert.True(window.IsManipulating);
        Win32.KillTimer(window.Handle, 1);
        PumpUntilRendered(window);

        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var expanded));
        Assert.True(expanded.Left < original.Left, $"Expected reserved left canvas, got {expanded.Left}.");
        Assert.Equal(original.Right, expanded.Right);
        VerifyPresentedRegion(window);

        window.CancelManipulation();
        PumpUntilRendered(window);

        Assert.False(window.IsManipulating);
        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var restored));
        Assert.Equal(original, restored);
        VerifyPresentedRegion(window);

        // Drag the top edge in both directions while keeping the bottom edge fixed.
        window.BeginManipulationAtScreen(new(original.Left + original.Width / 2, original.Top + 3));
        Assert.True(window.IsManipulating);
        Win32.KillTimer(window.Handle, 1);
        PumpUntilRendered(window);
        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var reserved));
        Assert.Equal(original.Left, reserved.Left);
        Assert.True(reserved.Top < original.Top);
        Assert.Equal(original.Bottom, reserved.Bottom);
        foreach (int offset in new[] { 40, -30, 60 })
        {
            var card = original;
            card.Top += offset;
            window.SetBounds(card);
            Assert.Equal(card, window.Bounds);
            Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var canvas));
            Assert.Equal(reserved, canvas);
        }

        window.CancelManipulation();
        // Until composition commits the new origin, only the snapshot should be visible.
        nint region = Win32.CreateRectRgn(0, 0, 0, 0);
        Assert.NotEqual(nint.Zero, region);
        try { Assert.Equal(1, GetWindowRgn(window.Handle, region)); } // NULLREGION
        finally { Win32.DeleteObject(region); }
        PumpUntilRendered(window);
        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out restored));
        Assert.Equal(original, restored);
        VerifyPresentedRegion(window);
    }

    private static void PumpUntilRendered(GroupWindow window)
    {
        var task = window.WhenRendered();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while ((!task.IsCompleted || timer.ElapsedMilliseconds < 60) && timer.ElapsedMilliseconds < 2000)
        {
            while (Win32.PeekMessage(out var message, 0, 0, 0, 1) != 0)
            {
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            Thread.Sleep(1);
        }
        Assert.True(task.IsCompletedSuccessfully);
    }

    private static void VerifyDisplayRefresh(GroupWindow window)
    {
        var original = window.ExpandedBounds;
        uint dpi = Win32.GetDpiForWindow(window.Handle);
        window.RefreshDisplay(original, dpi);
        // Simulate the OS resizing the HWND from 150% to 125% after layout was applied.
        Assert.NotEqual(0, Win32.SetWindowPos(window.Handle, 0, original.Left, original.Top,
            original.Width * 5 / 6, original.Height * 5 / 6, 0x0014));
        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var clipped));
        Assert.True(clipped.Width < original.Width);
        window.RefreshDisplay(original, dpi);
        Assert.NotEqual(0, Win32.GetWindowRect(window.Handle, out var restored));
        Assert.Equal(original, restored);
        VerifyPresentedRegion(window);
    }

    private static void VerifyInterruptedTabMotion(GroupWindow window, DesktopGroup first, DesktopGroup second)
    {
        first.Members = ["a.txt", "b.txt"];
        second.Members = ["c.txt"];
        window.RefreshMembers();
        Win32.SendMessage(window.Handle, 0x000F, 0, 0);
        long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        long tick = System.Diagnostics.Stopwatch.Frequency / 60;
        var bounds = window.Bounds;
        foreach (var tab in new[] { second, first, second, first })
        {
            window.ShowTab(tab.Id);
            window.AdvanceAnimation(timestamp += tick);
            Assert.Equal(tab.Id, window.Group.Id);
            Assert.Equal(bounds, window.Bounds);
        }
        window.AnimateDrop(new(bounds.Left + 90, bounds.Top + 60), first.Members);
        for (int i = 0; i < 60; i++) window.AdvanceAnimation(timestamp += tick);
        Assert.False(window.AdvanceAnimation(timestamp + tick));
        Assert.Equal(bounds, window.Bounds);
    }

    private static void VerifyFirstCaptionLineIsVisible()
    {
        const int width = 100, height = 44;
        using var text = new CompositionCanvas();
        text.Draw(width, height, ink =>
            ink.DrawText("项目资料\nEdge", new(0, 0, width, height), 16, 400, 0xFFFFFFFF,
                wrap: true, lineHeight: 22));
        var pixels = text.CopyPixels();
        int InkRows(int start, int end) => Enumerable.Range(start, end - start).Count(row =>
            Enumerable.Range(0, width).Any(column => pixels[(row * width + column) * 4 + 3] > 32));

        Assert.True(InkRows(0, 22) >= 9);
        Assert.True(InkRows(22, 44) >= 9);
    }

    [Fact]
    public void ComputeBoundsAnchorsBelowFlipsNearBottomAndClampsToWorkArea()
    {
        var workArea = new Win32.Rect(0, 0, 1920, 1040);

        var below = GroupTitleDialog.ComputeBounds(new(100, 200, 340, 36), default, workArea, 96);
        Assert.Equal(100, below.Left);
        Assert.Equal(242, below.Top);
        Assert.Equal(340, below.Width);
        Assert.Equal(56, below.Height);

        var flipped = GroupTitleDialog.ComputeBounds(new(100, 990, 340, 36), default, workArea, 96);
        Assert.Equal(928, flipped.Top);

        var clampedRight = GroupTitleDialog.ComputeBounds(new(1820, 200, 320, 36), default, workArea, 96);
        Assert.Equal(1920 - 12 - clampedRight.Width, clampedRight.Left);

        var narrowTab = GroupTitleDialog.ComputeBounds(new(500, 200, 100, 30), default, workArea, 96);
        Assert.Equal(296, narrowTab.Width);
        Assert.Equal(500 + (100 - 296) / 2, narrowTab.Left);
    }

    [Fact]
    public void CreatePaletteUsesWinUiButtonColorsInLightAndDarkModes()
    {
        byte[] accentPalette =
        [
            0, 0, 0, 0,               // AccentLight3
            0x4C, 0xC2, 0xFF, 0,      // AccentLight2
            0, 0, 0, 0,               // AccentLight1
            0, 0, 0, 0,               // Accent
            0x00, 0x67, 0xC0, 0,      // AccentDark1
        ];
        var light = GroupTitleDialog.CreatePalette(light: true, accentPalette);
        Assert.Equal(0xFF0067C0u, light.Accent);
        Assert.Equal(0xE60067C0u, light.AccentHover);
        Assert.Equal(0xFFFFFFFFu, light.AccentGlyph);
        Assert.Equal(0xB3FFFFFFu, light.GhostRest);

        var dark = GroupTitleDialog.CreatePalette(light: false, accentPalette);
        Assert.Equal(0xFF4CC2FFu, dark.Accent);
        Assert.Equal(0xCC4CC2FFu, dark.AccentPressed);
        Assert.Equal(0xFF000000u, dark.AccentGlyph);
        Assert.Equal(0x0FFFFFFFu, dark.GhostRest);

        Assert.Equal(0xFF005FB8u, GroupTitleDialog.CreatePalette(light: true, []).Accent);
        Assert.Equal(0xFF60CDFFu, GroupTitleDialog.CreatePalette(light: false, []).Accent);
    }

    [Fact]
    public void LerpColorHandlesDecreasingAlphaAndColorChannels() =>
        Assert.Equal(0xE6003C94u, GroupTitleDialog.LerpColor(0xFF004CB0u, 0xCC002C78u, 0.5f));

    [Fact]
    public void SelectWindowMergeTargetIndexUsesSeamHysteresisAcrossAdjacentTargets()
    {
        LayoutRect[] candidates =
        [
            new(200, 100, 300, 200),
            new(200, 300, 300, 200),
        ];
        var proposed = new LayoutRect(150, 220, 240, 160);
        const int seamMargin = 12;

        // Pointer inside top target selects index 0.
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(250, 280), -1, seamMargin));
        // Crossing into bottom target within 12px seam margin keeps index 0 (no seam jitter).
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(250, 306), 0, seamMargin));
        // Moving > 12px past the seam switches decisively to index 1.
        Assert.Equal(1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(250, 314), 0, seamMargin));
        // Wiggling back within 12px above the seam keeps index 1.
        Assert.Equal(1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(250, 294), 1, seamMargin));
        // Leaving the target beyond the 12px margin exits the merge even though the dragged rectangle overlaps.
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(50, 50), 1, seamMargin));
        // The whole-window overlap fallback only applies to legacy callers that pass no pointer.
        Assert.Equal(1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, default, 1, seamMargin));
    }

    [Fact]
    public void SelectWindowMergeTargetIndexWaitsForPointerInsteadOfWindowOverlap()
    {
        LayoutRect[] candidates = [new(200, 300, 300, 200)];
        const int seamMargin = 12;
        // Title-bar drag from above: the proposed rectangle already covers a quarter of the lower group.
        var proposed = new LayoutRect(180, 150, 340, 200);
        Assert.True(GroupTabs.MergeOverlap(proposed, candidates[0]) > GroupTabs.MergeThreshold);

        // Pointer still above the target: no merge, so the window keeps its full size and normal snapping.
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 280), -1, seamMargin));
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 292), -1, seamMargin));
        // Pointer entering the resting bounds triggers the merge.
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 300), -1, seamMargin));
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 450), -1, seamMargin));

        // Inside the target keeps it.
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 400), 0, seamMargin));
        // Within 12dp outside the target keeps it.
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(188, 400), 0, seamMargin));
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 511), 0, seamMargin));
        // More than 12dp outside the target into blank desktop exits the merge.
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(180, 400), 0, seamMargin));
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 513), 0, seamMargin));
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, proposed, new(300, 600), 0, seamMargin));
    }

    [Fact]
    public void SelectWindowMergeTargetIndexFallsBackToOverlapOnlyWithoutPointer()
    {
        LayoutRect[] candidates = [new(0, 0, 200, 200), new(400, 0, 200, 200)];
        const int seamMargin = 12;

        // Legacy callers pass no pointer and keep the whole-window overlap decision.
        var covered = new LayoutRect(400, 20, 200, 200);
        Assert.Equal(1, GroupTabs.SelectWindowMergeTargetIndex(candidates, covered, default, -1, seamMargin));
        var below = new LayoutRect(10, 160, 200, 200);
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, below, default, -1, seamMargin));
        // Below 10% overlap nothing merges, and the sticky margin for the current target is still lower.
        var slight = new LayoutRect(10, 184, 200, 200);
        Assert.True(GroupTabs.MergeOverlap(slight, candidates[0]) is > GroupTabs.MergeThreshold * 0.72 and < GroupTabs.MergeThreshold);
        Assert.Equal(-1, GroupTabs.SelectWindowMergeTargetIndex(candidates, slight, default, -1, seamMargin));
        Assert.Equal(0, GroupTabs.SelectWindowMergeTargetIndex(candidates, slight, default, 0, seamMargin));
    }

    private static void ExerciseRepeatedMergeHoverCycles(DesktopIconFont font)
    {
        var actions = new WindowActions(font);
        var sourceGroup = new DesktopGroup { Title = "分组 3", Members = ["a.txt", "b.txt"] };
        var targetGroup = new DesktopGroup { Title = "分组 2", Members = ["c.txt", "d.txt", "e.txt"] };
        using var source = new GroupWindow(actions, 0, new(sourceGroup, [sourceGroup], sourceGroup),
            new(40, 120, 280, 180), new(), true);
        using var target = new GroupWindow(actions, 0, new(targetGroup, [targetGroup], targetGroup),
            new(360, 120, 380, 220), new(), true);
        source.ConfigureCollapse(true, CollapseAnimationSpeed.Moderate);
        target.ConfigureCollapse(true, CollapseAnimationSpeed.Moderate);
        actions.Target = target;

        int Scale(int value) => LayoutScale.ToPixels(value, Math.Max(96u, Win32.GetDpiForWindow(source.Handle)));
        var grab = new Win32.Point(Scale(20), Scale(20));
        var insideTarget = new Win32.Point(target.Bounds.Left + Scale(90) - source.Bounds.Left,
            target.Bounds.Top + Scale(90) - source.Bounds.Top);
        var outsideTarget = new Win32.Point(Scale(20), Scale(20));

        long ts = System.Diagnostics.Stopwatch.GetTimestamp();
        long frameTicks = System.Diagnostics.Stopwatch.Frequency / 60;
        var proc = System.Diagnostics.Process.GetCurrentProcess();

        static void PumpMessages()
        {
            while (Win32.PeekMessage(out var msg, 0, 0, 0, 1) != 0)
            {
                Win32.TranslateMessage(in msg);
                Win32.DispatchMessage(in msg);
            }
        }

        void PumpFrames(int count, Win32.Point? moveBase = null)
        {
            for (int f = 0; f < count; f++)
            {
                if (moveBase is { } pt)
                    Mouse(source, 0x0200, new(pt.X + (f % 5) * 2, pt.Y + (f % 3) * 2));
                ts += frameTicks;
                source.AdvanceAnimation(ts);
                target.AdvanceAnimation(ts);
                var t1 = source.WhenRendered();
                var t2 = target.WhenRendered();
                long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency;
                while ((!t1.IsCompleted || !t2.IsCompleted) && System.Diagnostics.Stopwatch.GetTimestamp() < deadline)
                {
                    PumpMessages();
                    Thread.Sleep(1);
                }
                PumpMessages();
            }
        }

        source.Invalidate();
        target.Invalidate();
        Win32.SendMessage(source.Handle, 0x000F, 0, 0);
        Win32.SendMessage(target.Handle, 0x000F, 0, 0);
        PumpMessages();
        Win32.GetWindowRect(source.Handle, out var initialSourceRect);
        Win32.GetWindowRect(target.Handle, out var initialTargetRect);

        long gc10 = 0, priv10 = 0, gc40 = 0, priv40 = 0;
        Mouse(source, 0x0201, grab);
        for (int i = 1; i <= 40; i++)
        {
            Mouse(source, 0x0200, insideTarget);
            PumpFrames(8, insideTarget);
            if (i == 1) VerifyPresentedRegion(target);
            Mouse(source, 0x0200, outsideTarget);
            PumpFrames(8, outsideTarget);
            if (i is 10 or 40)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                long gc = GC.GetTotalMemory(true);
                proc.Refresh();
                long priv = proc.PrivateMemorySize64;
                if (i == 10) (gc10, priv10) = (gc, priv);
                else (gc40, priv40) = (gc, priv);
            }
        }
        Mouse(source, 0x0202, outsideTarget);
        long gcDelta = gc40 - gc10;
        long privDelta = priv40 - priv10;
        Assert.True(gcDelta < 5 * 1048576L, $"Managed heap grew by {gcDelta / 1048576.0:F2} MB ({gc10 / 1048576.0:F2} -> {gc40 / 1048576.0:F2}).");
        Assert.True(privDelta < 25 * 1048576L, $"Private memory grew by {privDelta / 1048576.0:F2} MB ({priv10 / 1048576.0:F2} -> {priv40 / 1048576.0:F2}).");

        Win32.GetWindowRect(source.Handle, out var finalSourceRect);
        Win32.GetWindowRect(target.Handle, out var finalTargetRect);
        Assert.Equal(initialSourceRect.Width, finalSourceRect.Width);
        Assert.Equal(initialSourceRect.Height, finalSourceRect.Height);
        Assert.Equal(initialTargetRect.Width, finalTargetRect.Width);
        Assert.Equal(initialTargetRect.Height, finalTargetRect.Height);
    }

    private static unsafe void VerifyPresentedRegion(GroupWindow group)
    {
        Assert.NotEqual(0, Win32.GetWindowRect(group.Handle, out var window));
        nint region = Win32.CreateRectRgn(0, 0, 0, 0);
        Assert.NotEqual(nint.Zero, region);
        try
        {
            Assert.NotEqual(0, GetWindowRgn(group.Handle, region));
            Win32.Rect clip = default;
            Assert.NotEqual(0, GetRgnBox(region, &clip));
            var card = group.Bounds;
            Assert.True(window.Left + clip.Left <= card.Left && window.Top + clip.Top <= card.Top &&
                        window.Left + clip.Right >= card.Right && window.Top + clip.Bottom >= card.Bottom);
        }
        finally
        {
            Win32.DeleteObject(region);
        }
    }

    private static void Mouse(GroupWindow window, uint message, Win32.Point point) =>
        Win32.SendMessage(window.Handle, message, 0, (nint)(unchecked((ushort)point.X) | (point.Y << 16)));

    private sealed class WindowActions(DesktopIconFont font) : IGroupWindowActions
    {
        public GroupWindow? Target { get; set; }
        public GroupWindow? MergedInto { get; private set; }
        public Win32.Rect BoundsAtMerge { get; private set; }
        public bool AcceptMerge { get; set; } = true;
        public Guid? Selected { get; private set; }
        public Guid? Detached { get; private set; }
        public List<Guid> Renamed { get; } = [];
        public List<Win32.Rect> RenameAnchors { get; } = [];
        public List<bool> CollapseChanges { get; } = [];
        public List<(GroupWindow Group, bool Captured)> Presses { get; } = [];
        public bool CanEdit => true;
        public void GroupPressed(GroupWindow group) => Presses.Add((group, group.IsManipulating));
        public bool ClientAnimationsEnabled { get; set; } = true;
        public IReadOnlyList<string> VisibleMembers(DesktopGroup group) => group.Members;
        public GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point) =>
            Target?.ContainsTabDropPoint(point) == true ? Target : null;
        public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds, Win32.Point pointer = default)
        {
            if (Target is not { } target) return null;
            LayoutRect[] candidates = [target.RestingBounds.ToLayout()];
            uint dpi = Math.Max(96u, Win32.GetDpiForWindow(source.Handle));
            int currentIndex = source.CurrentMergeTarget == target ? 0 : -1;
            int selected = GroupTabs.SelectWindowMergeTargetIndex(candidates, proposedBounds.ToLayout(),
                pointer.ToLayout(), currentIndex, LayoutScale.ToPixels(12, dpi));
            return selected >= 0 ? target : null;
        }
        public bool MergeGroups(GroupWindow source, GroupWindow target, Win32.Point dropPoint = default)
        {
            BoundsAtMerge = source.Bounds;
            MergedInto = AcceptMerge ? target : null;
            return AcceptMerge;
        }
        public void SelectTab(GroupWindow window, Guid tabId) => Selected = tabId;
        public void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds)
        {
            MergedInto = FindMergeTarget(source, point);
            if (MergedInto is null) Detached = tabId;
        }
        public DesktopItemVisual? FindVisual(string name) => null;
        public GroupItemGrid.Metrics GetItemGridMetrics(uint dpi) => GroupItemGrid.Metrics.Create(48, dpi, font);
        public GroupSnap CreateGroupSnap(GroupWindow group) => new([], [], new() { Enabled = false });
        public (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint) => default;
        public void DropItem(GroupWindow source, string name, Win32.Point screenPoint) { }
        public void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical) { }
        public void SaveGroupBounds(GroupWindow group) { }
        public void SaveGroupCollapse(GroupWindow window, bool collapsed)
        {
            CollapseChanges.Add(collapsed);
            var next = new DesktopGroup { Id = window.Anchor.Id, Title = window.Anchor.Title, IsCollapsed = collapsed };
            window.UpdateLayout(new(next, [next], next));
        }
        public void ShowGroupMenu(GroupWindow group) { }
        public void RenameGroup(Guid groupId, Win32.Rect anchor)
        {
            Renamed.Add(groupId);
            RenameAnchors.Add(anchor);
        }
        public void OpenItem(GroupWindow source, string name) { }
        public void AddDroppedFiles(Guid groupId, string[] paths) { }
    }
}
