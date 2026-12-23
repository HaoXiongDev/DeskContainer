using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class GroupActivationTests
{
    private const uint LeftDown = 0x0201, LeftUp = 0x0202, RightDown = 0x0204;

    [Fact]
    public void DesktopAndGroupFileCommandsRespectModifiers()
    {
        Assert.Equal(FileCommand.Delete, ApplicationHost.ResolveFileKey(0x2E, false, false));
        Assert.Equal(FileCommand.DeletePermanently, ApplicationHost.ResolveFileKey(0x2E, false, true));
        Assert.Equal(FileCommand.Copy, ApplicationHost.ResolveFileKey(0x43, true, false));
        Assert.Equal(FileCommand.CopyPaths, ApplicationHost.ResolveFileKey(0x43, true, true));
        Assert.Equal(FileCommand.Cut, ApplicationHost.ResolveFileKey(0x58, true, false));
        Assert.Equal(FileCommand.Paste, ApplicationHost.ResolveFileKey(0x56, true, false));
        Assert.Equal(FileCommand.Undo, ApplicationHost.ResolveFileKey(0x5A, true, false));
        Assert.Equal(FileCommand.None, ApplicationHost.ResolveFileKey(0x5A, true, true));
        Assert.Equal(FileCommand.None, ApplicationHost.ResolveFileKey(0x5A, false, false));
        Assert.Equal(FileCommand.None, ApplicationHost.ResolveFileKey(0x56, false, false));
        Assert.Equal(FileCommand.Rename, ApplicationHost.ResolveFileKey(0x71, false, false));
        Assert.Equal(FileCommand.NewFolder, ApplicationHost.ResolveFileKey(0x4E, true, true));
        Assert.Equal(FileCommand.Properties, ApplicationHost.ResolveFileKey(0x0D, false, false, alt: true));
        Assert.Equal(FileCommand.Menu, ApplicationHost.ResolveFileKey(0x79, false, true));
        Assert.Equal(FileCommand.None, ApplicationHost.ResolveFileKey(0x2E, false, false, alt: true));
    }

    [Fact]
    public void HookTrackedButtonsSurviveAHiddenSystemState()
    {
        var state = new MouseButtonState();
        // Without an installed hook only the system state is available, which is the compatible fallback.
        Assert.False(state.IsTracking);
        Assert.False(state.IsHeld(DesktopMouse.LeftButton));
        Assert.Equal(Win32.GetAsyncKeyState(DesktopMouse.LeftButton) < 0, state.IsPressed(DesktopMouse.LeftButton));

        state.Start();
        Assert.True(state.IsTracking);
        state.Record(LeftDown);
        // UIPI hides the press from GetAsyncKeyState, yet the hook still reports the held button.
        Assert.True(state.IsHeld(DesktopMouse.LeftButton));
        Assert.True(state.IsPressed(DesktopMouse.LeftButton));

        state.Record(LeftUp);
        Assert.False(state.IsHeld(DesktopMouse.LeftButton));
        Assert.Equal(Win32.GetAsyncKeyState(DesktopMouse.LeftButton) < 0, state.IsPressed(DesktopMouse.LeftButton));

        // A stopped hook never claims a held button, so a finished gesture cannot be kept alive.
        state.Stop();
        Assert.False(state.IsTracking);
        state.Record(LeftDown);
        Assert.False(state.IsHeld(DesktopMouse.LeftButton));
        Assert.Equal(Win32.GetAsyncKeyState(DesktopMouse.LeftButton) < 0, state.IsPressed(DesktopMouse.LeftButton));
    }

    [Fact]
    public void LogicalButtonsMapToThePhysicalKeysGetAsyncKeyStateReports()
    {
        Assert.Equal(DesktopMouse.LeftButton, MouseButtonState.VirtualKeyOf(DesktopMouse.LeftButton, swapped: false));
        Assert.Equal(DesktopMouse.RightButton, MouseButtonState.VirtualKeyOf(DesktopMouse.RightButton, swapped: false));
        Assert.Equal(DesktopMouse.RightButton, MouseButtonState.VirtualKeyOf(DesktopMouse.LeftButton, swapped: true));
        Assert.Equal(DesktopMouse.LeftButton, MouseButtonState.VirtualKeyOf(DesktopMouse.RightButton, swapped: true));

        // The record has to line up with DesktopMouse.PrimaryVirtualKey, which the drag polls.
        Assert.Equal(DesktopMouse.PrimaryVirtualKey, MouseButtonState.VirtualKeyOf(DesktopMouse.LeftButton, DesktopMouse.IsSwapped));
        var state = new MouseButtonState();
        state.Start();
        state.Record(LeftDown);
        Assert.True(state.IsHeld(DesktopMouse.PrimaryVirtualKey));
        Assert.False(state.IsHeld(MouseButtonState.VirtualKeyOf(DesktopMouse.RightButton, DesktopMouse.IsSwapped)));
        state.Record(LeftUp);
        Assert.False(state.IsHeld(DesktopMouse.PrimaryVirtualKey));
        state.Record(RightDown);
        Assert.True(state.IsHeld(MouseButtonState.VirtualKeyOf(DesktopMouse.RightButton, DesktopMouse.IsSwapped)));
        state.Stop();
    }

    [Fact]
    public async Task GroupClickActivatesWithoutChangingZOrderAndKeepsADragAlive()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var activation = new TestActivationContext();
                ExerciseGroupActivation();
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static unsafe void ExerciseGroupActivation()
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var ole = new OleApartment();
        var actions = new GroupActions(new DesktopIconFont(96));
        var group = new DesktopGroup { Title = "分组" };
        using var window = new GroupWindow(actions, 0, new(group, [group], group), new(40, 120, 320, 220), new(), true);

        // A press has to take the foreground back from an elevated window such as Task Manager.
        Assert.Equal(1, Win32.SendMessage(window.Handle, 0x0021, (nuint)window.Handle, 0)); // WM_MOUSEACTIVATE / MA_ACTIVATE

        // Activation may not raise the group above Task Manager or a normal application, while an explicit
        // placement that passes SWP_NOACTIVATE keeps its own Z order.
        Assert.Equal(0x7u, AdjustedFlags(0x0003)); // SWP_NOSIZE | SWP_NOMOVE
        Assert.Equal(0x0013u, AdjustedFlags(0x0013)); // SWP_NOACTIVATE | SWP_NOZORDER stays untouched
        Assert.Equal(0x0010u, AdjustedFlags(0x0010)); // SWP_NOACTIVATE alone still keeps its explicit order

        uint AdjustedFlags(uint flags)
        {
            var position = new Win32.WindowPosition { Window = window.Handle, Flags = flags };
            Assert.Equal(0, Win32.SendMessage(window.Handle, 0x0046, 0, (nint)(&position)));
            return position.Flags;
        }

        uint dpi = Math.Max(96u, Win32.GetDpiForWindow(window.Handle));
        var grab = new Win32.Point(LayoutScale.ToPixels(20, dpi), LayoutScale.ToPixels(20, dpi));
        var origin = window.Bounds;
        actions.HeldButtons.Add(DesktopMouse.PrimaryVirtualKey);
        Mouse(window, LeftDown, grab);
        Assert.True(window.IsManipulating);
        Mouse(window, 0x0200, new(grab.X + LayoutScale.ToPixels(60, dpi), grab.Y + LayoutScale.ToPixels(40, dpi)));
        Assert.True(window.IsManipulating);

        // Task Manager still owns the foreground, so GetAsyncKeyState reports nothing. The hook keeps the
        // button held, and the polling timer must keep dragging instead of ending the gesture.
        Win32.SendMessage(window.Handle, 0x0113, 1, 0); // WM_TIMER, drag timer
        Assert.True(window.IsManipulating);

        // Losing the capture must not end a gesture whose button is still held either.
        Win32.ReleaseCapture();
        Win32.SendMessage(window.Handle, 0x0215, 0, 0); // WM_CAPTURECHANGED
        Assert.True(window.IsManipulating);

        // A real release always ends the gesture, even without WM_LBUTTONUP and without the capture.
        actions.HeldButtons.Clear();
        Win32.SendMessage(window.Handle, 0x0215, 0, 0);
        Assert.False(window.IsManipulating);

        // The same drag is still able to finish through the polling timer.
        window.SetBounds(origin);
        actions.HeldButtons.Add(DesktopMouse.PrimaryVirtualKey);
        Mouse(window, LeftDown, grab);
        Assert.True(window.IsManipulating);
        Win32.SendMessage(window.Handle, 0x0113, 1, 0);
        Assert.True(window.IsManipulating);
        actions.HeldButtons.Clear();
        Win32.SendMessage(window.Handle, 0x0113, 1, 0);
        Assert.False(window.IsManipulating);
        window.SetBounds(origin);
        Assert.NotEqual(window.Handle, Win32.GetCapture());
    }

    private static void Mouse(GroupWindow window, uint message, Win32.Point point) =>
        Win32.SendMessage(window.Handle, message, 0, (nint)(unchecked((ushort)point.X) | (point.Y << 16)));

    private sealed class GroupActions(DesktopIconFont font) : IGroupWindowActions
    {
        public HashSet<int> HeldButtons { get; } = [];
        public bool CanEdit => true;
        public IReadOnlyList<string> VisibleMembers(DesktopGroup group) => group.Members;
        public bool IsPointerButtonHeld(int virtualKey) => HeldButtons.Contains(virtualKey);
        public (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint) => default;
        public void DropItem(GroupWindow source, string name, Win32.Point screenPoint) { }
        public DesktopItemVisual? FindVisual(string name) => null;
        public GroupItemGrid.Metrics GetItemGridMetrics(uint dpi) => GroupItemGrid.Metrics.Create(48, dpi, font);
        public GroupSnap CreateGroupSnap(GroupWindow group) => new([], [], new() { Enabled = false });
        public void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical) { }
        public void SaveGroupBounds(GroupWindow group) { }
        public GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point) => null;
        public GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds, Win32.Point pointer = default) => null;
        public bool MergeGroups(GroupWindow source, GroupWindow target, Win32.Point dropPoint = default) => false;
        public void SelectTab(GroupWindow window, Guid tabId) { }
        public void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds) { }
        public void ShowGroupMenu(GroupWindow group) { }
        public void RenameGroup(Guid groupId, Win32.Rect anchor) { }
        public void OpenItem(GroupWindow source, string name) { }
        public void AddDroppedFiles(Guid groupId, string[] paths) { }
    }
}
