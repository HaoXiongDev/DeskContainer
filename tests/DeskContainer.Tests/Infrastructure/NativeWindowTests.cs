using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class NativeWindowTests
{
    [Theory]
    [InlineData(1, true, true)]
    [InlineData(3, false, true)]
    [InlineData(3, true, false)]
    [InlineData(4, true, true)]
    [InlineData(5, true, false)]
    public void FileDragOverridesFullscreenButRespectsPresentationAndUnavailableDesktop(
        int notificationState, bool dragging, bool expectedHidden)
    {
        Assert.Equal(expectedHidden, DesktopCoordinates.SuppressOverlay(notificationState, dragging));
    }

    [Fact]
    public void TopmostRepairPreservesBoundsAndDoesNotReorderAnAlreadyTopmostWindow()
    {
        int positionChanges = 0;
        using var window = new NativeWindow("", 0x80000000, 0x08000080, new(-30000, -30000, 80, 60), 0,
            (message, _, _) =>
            {
                if (message == 0x47) positionChanges++; // WM_WINDOWPOSCHANGED
                return null;
            }, _ => { });
        nint handle = window.Handle;
        Assert.NotEqual(0, Win32.GetWindowRect(handle, out var original));
        Assert.True(NativeWindow.EnsureVisibleTopmost(handle));
        Assert.NotEqual(0, Win32.IsWindowVisible(handle));
        Assert.NotEqual(0, Win32.GetWindowLong(handle, -20) & 8);
        Assert.NotEqual(handle, Win32.GetForegroundWindow());

        int before = positionChanges;
        Assert.True(NativeWindow.EnsureVisibleTopmost(handle));
        Assert.Equal(before, positionChanges);

        Assert.NotEqual(0, Win32.SetWindowPos(handle, -2, 0, 0, 0, 0, 0x13)); // HWND_NOTOPMOST
        Assert.Equal(0, Win32.GetWindowLong(handle, -20) & 8);
        Assert.True(NativeWindow.EnsureVisibleTopmost(handle));
        Assert.NotEqual(0, Win32.GetWindowLong(handle, -20) & 8);
        Win32.ShowWindow(handle, 0);
        Assert.True(NativeWindow.EnsureVisibleTopmost(handle));
        Assert.NotEqual(0, Win32.IsWindowVisible(handle));
        Assert.NotEqual(0, Win32.GetWindowRect(handle, out var restored));
        Assert.Equal(original, restored);
    }

    [Fact]
    public void FullScreenUsesMonitorAndClientAreaInsteadOfMaximizedFrame()
    {
        var screen = new Win32.Rect(-1920, -100, 1920, 1080);
        var work = new Win32.Rect(-1920, -100, 1920, 1040);
        Assert.False(DesktopCoordinates.IsFullScreen(screen, work, work, true));
        Assert.False(DesktopCoordinates.IsFullScreen(screen, work, work, false));
        Assert.False(DesktopCoordinates.IsFullScreen(screen, screen, screen, true));
        Assert.False(DesktopCoordinates.IsFullScreen(screen, work, new(0, 0, 1920, 1080), false));
        Assert.True(DesktopCoordinates.IsFullScreen(screen, work, screen, true));
        Assert.True(DesktopCoordinates.IsFullScreen(screen, screen, screen, false));
    }

    [Fact]
    public async Task ConcurrentWindowLifetimesRouteMessagesToTheirOwnHandlers()
    {
        const int workers = 4;
        const uint probe = 0x8001; // WM_APP + 1
        using var start = new Barrier(workers);
        await Task.WhenAll(Enumerable.Range(1, workers).Select(worker =>
            Task.Factory.StartNew(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                for (int i = 0; i < 32; i++)
                {
                    nint token = worker * 100 + i;
                    using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 80, 60), 0,
                        (message, _, _) => message == probe ? token : null, _ => { });
                    Assert.Equal(token, Win32.SendMessage(window.Handle, probe, 0, 0));
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
    }
}
