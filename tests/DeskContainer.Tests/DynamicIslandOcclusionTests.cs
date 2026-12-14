using DeskContainer.Core;
using DeskContainer.Core.DynamicIsland;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DynamicIslandOcclusionTests
{
    [Fact]
    public void AppleMorphOvershootsAndReversesFromCurrentSize()
    {
        var width = new InterruptibleTween(254);
        width.Retarget(414, 0.43f, IslandEaseKind.AppleSpring);
        for (int i = 0; i < 5; i++) width.Advance(0.05f);
        Assert.InRange(width.Value, 414.01f, 422);
        float current = width.Value;
        width.Retarget(254, 0.43f, IslandEaseKind.AppleSpring);
        Assert.Equal(current, width.Value);
        width.Advance(0.016f);
        Assert.InRange(width.Value, 254.01f, current - 0.01f);
        width.Retarget(254, 0.43f, IslandEaseKind.AppleSpring, reducedMotion: true);
        Assert.Equal(254, width.Value);
        Assert.False(width.IsRunning);
    }

    [Fact]
    public void AutoHideGripRetractsWithClickThroughOnTopOcclusion()
    {
        var input = new IslandOcclusionInput(
            ForegroundState: ForegroundOcclusionState.TopOccluded,
            Strategy: IslandAvoidanceStrategy.AutoHideGrip,
            QuietInFullscreen: true,
            DockOffsetDip: 250,
            MonitorWidthDip: 1920,
            ShellWidthDip: 248,
            HasTransient: false,
            IsTransientGhost: false,
            IsExpanded: false,
            IsDragOver: false,
            IsAltHeld: false,
            EnableAltClickThrough: true,
            IsSummaryOpen: false,
            IsDwellPeek: false);

        var placement = IslandOcclusionStateMachine.Evaluate(input);

        Assert.False(placement.Visible);
        Assert.True(placement.ShowGrip);
        Assert.True(placement.ClickThrough);
    }

    [Fact]
    public void DwellTrackerRejectsBriefSweepAndTriggersAt200Ms()
    {
        var tracker = new IslandDwellTracker();

        Assert.False(tracker.Update(inEdgeZone: true, canCharge: true, nowMs: 1000, thresholdMs: 200));
        Assert.True(tracker.IsCharging);
        Assert.False(tracker.Update(inEdgeZone: true, canCharge: true, nowMs: 1199, thresholdMs: 200));
        Assert.False(tracker.Update(inEdgeZone: false, canCharge: true, nowMs: 1200, thresholdMs: 200));
        Assert.False(tracker.IsCharging);

        Assert.False(tracker.Update(inEdgeZone: true, canCharge: true, nowMs: 2000, thresholdMs: 200));
        Assert.True(tracker.Update(inEdgeZone: true, canCharge: true, nowMs: 2200, thresholdMs: 200));
    }

    [Fact]
    public void SafeDockAvoidsRight138DipCaptionButtonsArea()
    {
        const double monitorWidth = 1920;
        const double shellWidth = 248;
        double clamped = IslandOcclusionStateMachine.ClampDockOffset(900, monitorWidth, shellWidth);

        double shellRightFromCenter = clamped + shellWidth / 2.0;
        double distanceFromRightEdge = monitorWidth / 2.0 - shellRightFromCenter;
        Assert.True(distanceFromRightEdge >= IslandOcclusionStateMachine.CaptionButtonsReservedDip);
    }

    [Fact]
    public void AltKeyEnablesGhostClickThroughWithReducedOpacity()
    {
        var input = new IslandOcclusionInput(
            ForegroundState: ForegroundOcclusionState.DesktopSafe,
            Strategy: IslandAvoidanceStrategy.AutoHideGrip,
            QuietInFullscreen: true,
            DockOffsetDip: 250,
            MonitorWidthDip: 1920,
            ShellWidthDip: 248,
            HasTransient: false,
            IsTransientGhost: false,
            IsExpanded: false,
            IsDragOver: false,
            IsAltHeld: true,
            EnableAltClickThrough: true,
            IsSummaryOpen: false,
            IsDwellPeek: false);

        var placement = IslandOcclusionStateMachine.Evaluate(input);

        Assert.True(placement.Visible);
        Assert.True(placement.ClickThrough);
        Assert.True(placement.GhostPassThrough);
        Assert.Equal(0.20f, placement.TargetOpacity, precision: 2);
    }

    [Fact]
    public void FluentCurvesAndCriticallyDampedSpringHaveZeroOvershoot()
    {
        float prevDecel = 0f;
        float prevAccel = 0f;
        for (int i = 0; i <= 100; i++)
        {
            float t = i / 100f;
            float d = IslandMotionMath.Evaluate(IslandEaseKind.FluentDecelerate, t);
            float a = IslandMotionMath.Evaluate(IslandEaseKind.FluentAccelerate, t);
            Assert.InRange(d, prevDecel - 0.0001f, 1f);
            Assert.InRange(a, prevAccel - 0.0001f, 1f);
            prevDecel = d;
            prevAccel = a;
        }

        var spring = new CriticallyDampedSpring(0f);
        spring.Retarget(200f);
        for (int i = 0; i < 60; i++)
        {
            spring.Advance(0.016f);
            Assert.InRange(spring.Value, 0f, 200.01f);
        }
    }

    [Fact]
    public void LegacyConfigWithoutDynamicIslandLoadsWithSafeDefaults()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """{ "groupSnap": { "gapDip": 8 } }""");

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);

        var island = settings.ResolveDynamicIsland();
        Assert.True(island.Enabled);
        Assert.Equal(IslandAvoidanceStrategy.AutoHideGrip, island.AvoidanceStrategy);
        Assert.Equal(200, island.DwellThresholdMs);
        Assert.True(island.QuietInFullscreen);
        Assert.True(island.EnableAltClickThrough);
    }
}
