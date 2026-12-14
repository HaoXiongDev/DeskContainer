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
    public void AppleSpringOvershootsAndPreservesVelocityWhenRetargeted()
    {
        var width = new IslandSpring(254f, 0.42f, 0.74f, 0.08f);
        width.SetTarget(414f);
        for (int i = 0; i < 5; i++)
        {
            Assert.True(width.Advance(0.05f));
        }

        Assert.True(width.Value > 414.01f);
        float current = width.Value;
        float velocity = width.Velocity;

        width.SetTarget(254f);
        Assert.Equal(current, width.Value, precision: 3);
        Assert.Equal(velocity, width.Velocity, precision: 3);
        for (int i = 0; i < 30; i++)
        {
            width.Advance(0.016f);
        }

        Assert.True(width.Value < current - 0.01f);
        for (int i = 0; i < 200 && !width.IsSettled; i++)
        {
            width.Advance(0.016f);
        }

        Assert.True(width.IsSettled);
        Assert.False(width.Advance(0.016f));
        Assert.Equal(254f, width.Value, precision: 3);
    }

    [Fact]
    public void MidFlightRetargetKeepsPresentationValueAndVelocityAcrossRepeatedInterruptions()
    {
        var width = new IslandSpring(254f, 0.42f, 0.74f, 0.08f);
        width.SetTarget(414f);
        for (int i = 0; i < 8; i++)
        {
            Assert.True(width.Advance(0.016f));
        }

        float expandingValue = width.Value;
        float expandingVelocity = width.Velocity;
        Assert.InRange(expandingValue, 254.01f, 413.99f);
        Assert.True(expandingVelocity > 0f);

        // Pointer leaves while the island is still expanding: reverse without a jump.
        width.SetTarget(254f);
        Assert.Equal(expandingValue, width.Value, precision: 3);
        Assert.Equal(expandingVelocity, width.Velocity, precision: 3);
        width.Advance(0.016f);
        Assert.True(width.Value > expandingValue);

        for (int i = 0; i < 8; i++)
        {
            width.Advance(0.016f);
        }

        float collapsingValue = width.Value;
        float collapsingVelocity = width.Velocity;
        Assert.True(collapsingVelocity < 0f);

        // Pointer re-enters mid-collapse: reverse again while inheriting current velocity.
        width.SetTarget(414f);
        Assert.Equal(collapsingValue, width.Value, precision: 3);
        Assert.Equal(collapsingVelocity, width.Velocity, precision: 3);
        width.Advance(0.016f);
        Assert.True(width.Value < collapsingValue);

        for (int i = 0; i < 300 && !width.IsSettled; i++)
        {
            width.Advance(0.016f);
        }

        Assert.True(width.IsSettled);
        Assert.False(width.Advance(0.016f));
        Assert.Equal(414f, width.Value, precision: 2);
        Assert.Equal(0f, width.Velocity, precision: 2);
    }

    [Fact]
    public void AppleSpringOpacityIsCriticallyDamped()
    {
        var opacity = new IslandSpring(1f, 0.22f, 1f, 0.002f);
        opacity.SetTarget(0.22f);
        for (int i = 0; i < 120; i++)
        {
            opacity.Advance(0.016f);
            Assert.InRange(opacity.Value, 0.219f, 1.001f);
        }

        Assert.InRange(opacity.Value, 0.219f, 0.221f);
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
