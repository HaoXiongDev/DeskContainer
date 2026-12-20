using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

[CollectionDefinition("Dock desktop", DisableParallelization = true)]
public sealed class DockDesktopCollection;

[Collection("Dock desktop")]
public sealed class DockTests
{
    [Fact]
    public async Task DockIslandCanRevealAndReverseWithoutTouchingExplorer()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var activation = new TestActivationContext();
                using var ole = new OleApartment();
                Exception? failure = null;
                var layout = DockLayout.Create(new(-30000, -30000, 1280, 720), 96, 4);
                using var dock = new DockIsland("测试", 96, _ => { }, () => { }, ex => failure = ex);
                dock.Start(layout.Start, true);
                Assert.Equal(0, Win32.IsWindowVisible(dock.Handle));
                dock.SetExpanded(true);
                Assert.NotEqual(0, Win32.IsWindowVisible(dock.Handle));
                dock.SetExpanded(false);
                long limit = Environment.TickCount64 + 2000;
                while (Win32.IsWindowVisible(dock.Handle) != 0 && Environment.TickCount64 < limit)
                {
                    if (Win32.PeekMessage(out var message, dock.Handle, 0, 0, 1) != 0)
                        Win32.DispatchMessage(in message);
                    else Thread.Sleep(5);
                }
                Assert.Null(failure);
                Assert.Equal(0, Win32.IsWindowVisible(dock.Handle));
            }
            catch (Exception error) { done.TrySetException(error); return; }
            done.SetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(-1920, 1920, 144)]
    [InlineData(0, 1920, 96)]
    [InlineData(1920, 1024, 120)]
    [InlineData(0, 1366, 144)]
    public void DockIslandsAreSeparatedAndCenteredOnEachMonitor(int x, int width, uint dpi)
    {
        var screen = new LayoutRect(x, -100, width, 900);
        var layout = DockLayout.Create(screen, dpi, 100);
        Assert.True(layout.Start.Right < layout.Apps.Left);
        Assert.True(layout.Apps.Right < layout.Status.Left);
        Assert.Equal(layout.Start.Height, layout.Apps.Height);
        Assert.Equal(layout.Status.Height, layout.Apps.Height);
        int expectedBottom = screen.Bottom - (int)Math.Round(DockLayout.BottomOffsetDip * dpi / 96d);
        Assert.Equal(expectedBottom, layout.Apps.Bottom);
        Assert.Equal(expectedBottom, layout.Start.Bottom);
        Assert.Equal(expectedBottom, layout.Status.Bottom);
        Assert.True(layout.Status.Right < screen.Right);
        int start = (layout.Apps.Width - layout.Capacity * layout.Slot) / 2;
        int Hit(int offset) => DockLayout.SlotIndex(offset, layout.Apps.Width, layout.Slot, layout.Capacity);
        Assert.Equal(-1, Hit(start - 1));
        Assert.Equal(0, Hit(start));
        Assert.Equal(layout.Capacity - 1, Hit(layout.Apps.Width - start - 1));
        Assert.Equal(-1, Hit(layout.Apps.Width - start));
    }

    [Fact]
    public void TooNarrowFailsBeforeTakeover() =>
        Assert.Throws<InvalidOperationException>(() => DockLayout.Create(new(0, 0, 400, 600), 96, 2));

    [Fact]
    public void HoverCanReverseAndRest()
    {
        var spring = new DockSpring();
        Assert.True(spring.Step(1, .04));
        Assert.InRange(spring.Value, .01, .99);
        for (int i = 0; i < 120; i++) spring.Step(0, 1d / 120);
        Assert.False(spring.Step(0, .02));
        Assert.Equal(0, spring.Value);
    }

    [Fact]
    public void SpringEaseMatchesNonLinearOutCurve()
    {
        Assert.Equal(0d, DockCurves.SpringEase(0d));
        Assert.Equal(1d, DockCurves.SpringEase(1d));
        double early = DockCurves.SpringEase(0.25d);
        double mid = DockCurves.SpringEase(0.5d);
        Assert.True(early > 0.6d, $"Expected strong ease-out at t=0.25, got {early}");
        Assert.True(mid > early && mid < 1d);
    }

    [Fact]
    public void SlideMotionReversesSmoothlyFromPresentedStateAndVelocity()
    {
        var slide = new DockSlideMotion(0d);
        slide.Retarget(1d);
        for (int i = 0; i < 6; i++) Assert.True(slide.Step(0.016d));
        double value = slide.Value;
        double velocity = slide.Velocity;
        Assert.InRange(value, 0.2d, 0.95d);
        Assert.True(velocity > 0d);

        slide.Retarget(0d);
        Assert.Equal(value, slide.Value);
        Assert.Equal(velocity, slide.Velocity);
        Assert.True(slide.Step(0.002d));
        Assert.True(slide.Value > value); // Momentum carries forward briefly before reversing.
        for (int i = 0; i < 60 && slide.IsMoving; i++) slide.Step(0.016d);
        Assert.False(slide.IsMoving);
        Assert.Equal(0d, slide.Value);
    }

    [Fact]
    public void AppleDodgeHandlesDwellThresholdsCancelRetractAndHoldOpen()
    {
        var dodge = new DockDodge();

        // Normal window: always visible, no dwell.
        var normal = dodge.Update(0, DockWindowState.Normal, pointerOnMonitor: false, distanceFromBottomDip: 500, holdOpen: false);
        Assert.True(normal.TargetVisible);
        Assert.False(normal.IsDwelling);

        // Maximized: hides off-screen, dwells at <= 8 DIP for 220ms.
        Assert.False(dodge.Update(100, DockWindowState.Maximized, true, 50, false).TargetVisible);
        var d0 = dodge.Update(200, DockWindowState.Maximized, true, 4, false);
        Assert.True(d0.IsDwelling);
        Assert.Equal(0d, d0.DwellProgress);
        var dHalf = dodge.Update(310, DockWindowState.Maximized, true, 4, false);
        Assert.True(dHalf.IsDwelling);
        Assert.InRange(dHalf.DwellProgress, 0.49d, 0.51d);

        // Moving out cancels dwell immediately.
        var canceled = dodge.Update(350, DockWindowState.Maximized, true, 12, false);
        Assert.False(canceled.IsDwelling);
        Assert.False(canceled.TargetVisible);

        // Fullscreen requires 360ms (still dwelling at 220ms, summoned at 360ms).
        Assert.True(dodge.Update(400, DockWindowState.Fullscreen, true, 2, false).IsDwelling);
        var fs220 = dodge.Update(620, DockWindowState.Fullscreen, true, 2, false);
        Assert.True(fs220.IsDwelling);
        Assert.False(fs220.TargetVisible);
        var fsDone = dodge.Update(760, DockWindowState.Fullscreen, true, 2, false);
        Assert.False(fsDone.IsDwelling);
        Assert.True(fsDone.TargetVisible);

        // Retract waits 180ms once pointer leaves 96 DIP, and cancels if pointer returns.
        Assert.True(dodge.Update(800, DockWindowState.Fullscreen, true, 120, false).TargetVisible);
        Assert.True(dodge.Update(900, DockWindowState.Fullscreen, true, 60, false).TargetVisible);
        Assert.True(dodge.Update(1000, DockWindowState.Fullscreen, true, 140, false).TargetVisible);
        Assert.False(dodge.Update(1180, DockWindowState.Fullscreen, true, 140, false).TargetVisible);

        // Hold open (Win key / Shell flyout / context menu) overrides dodge.
        Assert.True(dodge.Update(1200, DockWindowState.Fullscreen, false, 500, holdOpen: true).TargetVisible);
        Assert.True(dodge.IsSummoned);
    }

    [Fact]
    public void RecoveryRejectsReusedHandleAndRestoresOnlyOriginalWindow()
    {
        nint hwnd = Win32.CreateWindowEx(0x08000080, "STATIC", "", 0x80000000, -30000, -30000, 10, 10,
            0, 0, Win32.GetModuleHandle(null), 0);
        Assert.NotEqual(0, hwnd);
        try
        {
            Win32.ShowWindow(hwnd, 4);
            var original = WindowVisibilityState.Read(hwnd)!.Value;
            var journal = new TaskbarJournal(false, [original]);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(journal, TaskbarJson.Default.TaskbarJournal);
            var saved = JsonSerializer.Deserialize(bytes, TaskbarJson.Default.TaskbarJournal)!.Bars.Single();
            Assert.Equal(original, saved);
            Win32.ShowWindow(hwnd, 0);
            Assert.True(TaskbarJournal.RestoreWindow(saved with { ProcessId = -1 }));
            Assert.Equal(0, Win32.IsWindowVisible(hwnd));
            Assert.False(TaskbarJournal.RestoreWindow(saved));
            for (int i = 0; i < 100 && Win32.IsWindowVisible(hwnd) == 0; i++)
            {
                if (Win32.PeekMessage(out var message, hwnd, 0, 0, 1) != 0)
                    Win32.DispatchMessage(in message);
                else Thread.Sleep(5);
            }
            Assert.True(TaskbarJournal.RestoreWindow(saved));
            Assert.NotEqual(0, Win32.IsWindowVisible(hwnd));
            Assert.False(TaskbarJournal.RestoreWindow(saved, reassert: true));
            Assert.True(TaskbarJournal.RestoreWindow(saved with { ProcessId = -1 }, reassert: true));
        }
        finally { Win32.DestroyWindow(hwnd); }
    }
}
