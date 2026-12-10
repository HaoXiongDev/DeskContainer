using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupTabInteractionTests
{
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

    private static void ExerciseWindow()
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var ole = new OleApartment();
        using var font = new DesktopIconFont(96);
        var actions = new WindowActions(font);
        var source = new DesktopGroup { Title = "截图" };
        var secondTab = new DesktopGroup { Title = "临时文件" };
        var destination = new DesktopGroup { Title = "项目资料" };
        using var first = new GroupWindow(actions, 0, new(source, [source, secondTab], source), new(0, 0, 530, 260), new(), true);
        using var second = new GroupWindow(actions, 0, new(destination, [destination], destination),
            new(180, 190, 530, 260), new(), true);
        actions.Target = second;
        int Scale(int value) => LayoutScale.ToPixels(value, Math.Max(96u, Win32.GetDpiForWindow(first.Handle)));
        var grab = new Win32.Point(Scale(20), Scale(20));
        var original = first.Bounds;
        var target = second.Bounds;
        Mouse(first, 0x0201, grab);
        Mouse(first, 0x0200, new(target.Left - Scale(60) - original.Left, target.Top + Scale(100) - original.Top));
        Mouse(first, 0x0202, grab);
        Assert.Same(second, actions.MergedInto);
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
    }

    private static void Mouse(GroupWindow window, uint message, Win32.Point point) =>
        Win32.SendMessage(window.Handle, message, 0, (nint)(unchecked((ushort)point.X) | (point.Y << 16)));

    private sealed class WindowActions(DesktopIconFont font) : IGroupWindowActions
    {
        public GroupWindow? Target { get; set; }
        public GroupWindow? MergedInto { get; private set; }
        public Guid? Selected { get; private set; }
        public Guid? Detached { get; private set; }
        public List<Guid> Renamed { get; } = [];
        public bool CanEdit => true;
        public IReadOnlyList<string> VisibleMembers(DesktopGroup group) => group.Members;
        public GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point) =>
            Target?.IsMergeHeader(point) == true ? Target : null;
        public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds) =>
            Target is { } target && GroupTabs.MergeOverlap(proposedBounds.ToLayout(), target.Bounds.ToLayout()) >=
                GroupTabs.MergeThreshold ? target : null;
        public void MergeGroups(GroupWindow source, GroupWindow target) => MergedInto = target;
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
        public void RenameGroup(Guid groupId) => Renamed.Add(groupId);
        public void OpenItem(string name) { }
        public void AddDroppedFiles(Guid groupId, string[] paths) { }
    }
}
