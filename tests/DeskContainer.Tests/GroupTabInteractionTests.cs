using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed partial class GroupTabInteractionTests
{
    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static partial nuint GetClassLongPtr(nint window, int index);

    [Fact]
    public async Task NativeWindowRoutesTitleDragTabClickDetachAndRename()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ExerciseWindow();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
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

        using var target = new RenderTargetBitmap(new PixelSize(192, 128));
        using (var context = target.CreateDrawingContext())
            canvas.Render(context);

        var first = ReadIcon(new PixelRect(4, 4, size, size));
        Assert.Contains(Enumerable.Range(0, size * size), pixel => first[pixel * 4 + 3] > 0);
        Assert.Equal(first, ReadIcon(new PixelRect(97, 73, size, size)));

        byte[] ReadIcon(PixelRect rect)
        {
            var result = new byte[byteCount];
            nint buffer = Marshal.AllocHGlobal(byteCount);
            try
            {
                target.CopyPixels(rect, buffer, byteCount, stride);
                Marshal.Copy(buffer, result, 0, byteCount);
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    private static void ExerciseWindow()
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var ole = new OleApartment();
        var font = new DesktopIconFont(96);
        var actions = new WindowActions(font);
        var source = new DesktopGroup { Title = "截图" };
        var secondTab = new DesktopGroup { Title = "临时文件" };
        var destination = new DesktopGroup { Title = "项目资料" };
        using var first = new GroupWindow(actions, 0, new(source, [source, secondTab], source), new(0, 0, 530, 260), new(), true);
        using var second = new GroupWindow(actions, 0, new(destination, [destination], destination),
            new(180, 190, 530, 260), new(), true);
        Assert.NotEqual((nuint)0, GetClassLongPtr(first.Handle, -26) & 0x0008); // GCL_STYLE / CS_DBLCLKS
        VerifyIconsAtMultipleOffsets();
        actions.Target = second;
        int Scale(int value) => LayoutScale.ToPixels(value, Math.Max(96u, Win32.GetDpiForWindow(first.Handle)));
        var grab = new Win32.Point(Scale(20), Scale(20));
        var original = first.Bounds;
        var target = second.Bounds;
        var move = new Win32.Point(target.Left - Scale(60) - original.Left, target.Top + Scale(100) - original.Top);
        Mouse(first, 0x0201, grab);
        Mouse(first, 0x0200, move);
        var droppedBounds = first.Bounds;
        Assert.NotEqual(original, droppedBounds);
        Mouse(first, 0x0202, grab);
        Assert.Same(second, actions.MergedInto);
        Assert.Equal(droppedBounds, actions.BoundsAtMerge);
        Assert.Equal(droppedBounds, first.Bounds);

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

        Mouse(first, 0x0203, tab);
        Mouse(second, 0x0203, grab);
        Mouse(first, 0x0203, new(Scale(20), Scale(65)));
        Assert.Equal([destination.Id, destination.Id], actions.Renamed);
        Assert.Equal(2, actions.RenameAnchors.Count);
        Assert.True(actions.RenameAnchors[0].Width > 0 && actions.RenameAnchors[0].Height > 0);
        Assert.Equal(second.Bounds.Left, actions.RenameAnchors[1].Left);
        Assert.Equal(second.Bounds.Top, actions.RenameAnchors[1].Top);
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
        public bool CanEdit => true;
        public IReadOnlyList<string> VisibleMembers(DesktopGroup group) => group.Members;
        public GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point) =>
            Target?.IsMergeHeader(point) == true ? Target : null;
        public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds) =>
            Target is { } target && GroupTabs.MergeOverlap(proposedBounds.ToLayout(), target.Bounds.ToLayout()) >=
                GroupTabs.MergeThreshold ? target : null;
        public bool MergeGroups(GroupWindow source, GroupWindow target)
        {
            BoundsAtMerge = source.Bounds;
            MergedInto = AcceptMerge ? target : null;
            return AcceptMerge;
        }
        public void SelectTab(GroupWindow window, Guid tabId) => Selected = tabId;
        public void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds) => Detached = tabId;
        public DesktopItemVisual? FindVisual(string name) => null;
        public GroupItemGrid.Metrics GetItemGridMetrics(uint dpi) => GroupItemGrid.Metrics.Create(48, dpi, font);
        public GroupSnap CreateGroupSnap(GroupWindow group) => new([], [], new() { Enabled = false });
        public (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint) => default;
        public void DropItem(GroupWindow source, string name, Win32.Point screenPoint) { }
        public void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical) { }
        public void SaveGroupBounds(GroupWindow group) { }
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
