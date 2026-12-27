using DeskContainer.App.Components;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests.Components;

public sealed class ComponentTests
{
    [Fact]
    public void MaximizingOnlyChangesTheRestingFormAndKeepsActiveInteraction()
    {
        var state = new IslandInteraction { Activity = true };
        state.Close();
        Assert.Equal(IslandForm.Pill, state.Form);
        state.UpdateMaximized(true);
        Assert.Equal(IslandForm.Sliver, state.Form);
        state.Update(0, true, true, false);
        state.Update(220, true, true, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Open();
        state.UpdateMaximized(false);
        Assert.Equal(IslandForm.Panel, state.Form);
        state.Update(300, false, false, false);
        state.Update(750, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.UpdateFiles(true, true);
        state.UpdateMaximized(true);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.HideShelf();
        state.UpdateMaximized(false);
        Assert.Equal(IslandForm.Sliver, state.Form);
    }

    [Fact]
    public void FilesKeepPillVisibleAcrossMaximizeAndPanelLeave()
    {
        var state = new IslandInteraction { Maximized = true };
        state.UpdateFiles(true, true);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Complete(0);
        state.Update(3000, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Open();
        state.Update(4000, false, false, false);
        state.Update(4450, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.UpdateFiles(false, false);
        Assert.Equal(IslandForm.Sliver, state.Form);
    }

    [Fact]
    public void HideSurvivesTextAndSceneChangesUntilNextFile()
    {
        var state = new IslandInteraction { Activity = true };
        state.UpdateFiles(true, true);
        state.Complete(0);
        state.HideShelf();
        state.UpdateFiles(true, false);
        state.Close();
        state.Update(3000, false, false, false);
        Assert.Equal(IslandForm.Sliver, state.Form);
        state.UpdateFiles(true, true);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.UpdateFiles(false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
    }

    [Fact]
    public void ExplicitCollapseUsesTheNormalLeaveDelay()
    {
        var state = new IslandInteraction();
        state.Open();
        state.Collapse();
        state.Update(0, false, false, false);
        state.Update(449, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Update(450, false, false, false);
        Assert.Equal(IslandForm.Sliver, state.Form);
    }
    [Fact]
    public void ApplyingSettingsRetriesStartupAndKeepsTheRunningInstanceUntilDisabled()
    {
        var component = new Probe();
        var slot = new ComponentSlot(component);
        Assert.Null(slot.SetEnabled(false));
        Assert.Throws<InvalidOperationException>(() => slot.SetEnabled(true));
        var running = slot.SetEnabled(true);
        Assert.NotNull(running);
        Assert.Same(running, slot.Instance);
        Assert.Same(running, slot.SetEnabled(true));
        Assert.Equal(0, component.Stops);
        Assert.Null(slot.SetEnabled(false));
        Assert.Null(slot.Instance);
        Assert.Null(slot.SetEnabled(false));
        Assert.Equal(1, component.Stops);
        Assert.NotSame(running, slot.SetEnabled(true));
        slot.Dispose();
        slot.Dispose();
        Assert.Equal(2, component.Stops);
    }

    [Fact]
    public void TimerKeepsPartialSecondsAcrossPauseAndCanRestartAfterExpiry()
    {
        var timer = new IslandTimer();
        timer.Toggle(100);
        timer.Toggle(850);
        Assert.False(timer.Running);
        Assert.Equal(1500, timer.Remaining(9000));
        timer.Toggle(10000);
        Assert.Equal(1499, timer.Remaining(10250));
        Assert.Equal(0, timer.Remaining(1510000));
        Assert.False(timer.Running);
        timer.Toggle(1520000);
        Assert.True(timer.Running);
        Assert.Equal(1499, timer.Remaining(1521000));
        timer.Reset();
        Assert.False(timer.Running);
        Assert.Equal(1500, timer.Remaining(1530000));
    }

    [Fact]
    public void FlyByCancelsAndEachExpansionNeedsItsOwnDwell()
    {
        var state = new IslandInteraction();
        state.Update(0, true, true, false);
        state.Update(219, false, false, false);
        state.Update(220, true, true, false);
        state.Update(439, true, true, false);
        Assert.Equal(IslandForm.Sliver, state.Form);
        state.Update(440, true, true, false);
        state.Update(900, false, true, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Update(910, true, true, false);
        state.Update(1130, true, true, false);
        Assert.Equal(IslandForm.Panel, state.Form);
    }

    [Fact]
    public void LeaveCanBeCancelledAndRestDependsOnSceneAndActivity()
    {
        var state = new IslandInteraction { Activity = true };
        state.Open();
        state.Update(0, false, false, false);
        state.Update(449, true, true, false);
        state.Update(500, false, false, false);
        state.Update(949, false, false, false);
        Assert.Equal(IslandForm.Panel, state.Form);
        state.Update(950, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Maximized = true;
        state.Close();
        Assert.Equal(IslandForm.Sliver, state.Form);
        state.Complete(1000);
        state.Update(3499, false, false, false);
        Assert.Equal(IslandForm.Pill, state.Form);
        state.Update(3500, false, false, false);
        Assert.Equal(IslandForm.Sliver, state.Form);
    }

    [Fact]
    public void DragDoesNotOpenAndClickAfterDwellKeepsPanelOpen()
    {
        var state = new IslandInteraction();
        state.Update(0, true, true, true);
        state.Update(500, true, true, true);
        Assert.False(state.Dwelling);
        state.Update(600, true, true, false);
        state.Update(820, true, true, false);
        state.Update(900, true, true, false);
        state.Update(1120, true, true, false);
        Assert.Equal(IslandForm.Panel, state.Form);
        state.Update(1130, true, true, true);
        state.Update(1200, true, true, false);
        Assert.Equal(IslandForm.Panel, state.Form);
    }

    [Fact]
    public void SliverContrastUsesLocalLumaAndKeepsPolarityAcrossSmallChanges()
    {
        Assert.True(IslandWindow.UseDarkInk(255, false));
        Assert.False(IslandWindow.UseDarkInk(0, true));
        Assert.True(IslandWindow.UseDarkInk(128, null));
        Assert.True(IslandWindow.UseDarkInk(115, true));
        Assert.False(IslandWindow.UseDarkInk(140, false));
        Assert.True(IslandWindow.UseDarkInk(144, false));
        Assert.False(IslandWindow.UseDarkInk(112, true));
    }

    [Fact]
    public void ScreenLumaUsesColorRefChannelOrder()
    {
        Assert.Equal(255, DeskContainer.Windows.DesktopLuma.Luma(0xFFFFFF));
        Assert.Equal(54, DeskContainer.Windows.DesktopLuma.Luma(0x0000FF));
        Assert.Equal(182, DeskContainer.Windows.DesktopLuma.Luma(0x00FF00));
        Assert.Equal(18, DeskContainer.Windows.DesktopLuma.Luma(0xFF0000));
    }

    private sealed class Probe : IDesktopComponent
    {
        private bool _fail = true;
        public int Stops { get; private set; }
        public string Name => "测试";

        public IDisposable Start()
        {
            if (!_fail) return new Instance(this);
            _fail = false;
            throw new InvalidOperationException();
        }

        private sealed class Instance(Probe owner) : IDisposable
        {
            public void Dispose() => owner.Stops++;
        }
    }
}
