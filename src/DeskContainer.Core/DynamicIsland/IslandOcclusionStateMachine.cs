namespace DeskContainer.Core.DynamicIsland;

public enum ForegroundOcclusionState
{
    DesktopSafe,
    TopOccluded,
    FullscreenQuiet,
}

public enum IslandAvoidanceStrategy
{
    AutoHideGrip,
    TitleBarSafeDock,
}

public readonly record struct IslandOcclusionInput(
    ForegroundOcclusionState ForegroundState,
    IslandAvoidanceStrategy Strategy,
    bool QuietInFullscreen,
    double DockOffsetDip,
    double MonitorWidthDip,
    double ShellWidthDip,
    bool HasTransient,
    bool IsTransientGhost,
    bool IsExpanded,
    bool IsDragOver,
    bool IsAltHeld,
    bool EnableAltClickThrough,
    bool IsSummaryOpen,
    bool IsDwellPeek);

public readonly record struct IslandHostPlacement(
    bool Visible,
    bool ShowGrip,
    bool ClickThrough,
    bool GhostPassThrough,
    double CenterOffsetDip,
    float TargetOpacity,
    bool IsDockDraggable,
    string DiagnosticLabel);

public static class IslandOcclusionStateMachine
{
    public const double CaptionButtonsReservedDip = 138;
    public const double EdgeSafetyMarginDip = 12;
    public const double DefaultTopMarginDip = 10;
    public const double TopEdgeTriggerHeightDip = 6;
    public const double TopEdgeTriggerHalfWidthDip = 120;
    public const double DefaultOcclusionBandDip = 48;

    public static (double MinOffsetDip, double MaxOffsetDip) ComputeSafeDockBounds(
        double monitorWidthDip,
        double shellWidthDip,
        double captionReservedDip = CaptionButtonsReservedDip)
    {
        double halfMonitor = Math.Max(200, monitorWidthDip / 2.0);
        double halfShell = Math.Max(40, shellWidthDip / 2.0);
        double maxRight = halfMonitor - captionReservedDip - EdgeSafetyMarginDip - halfShell;
        double minLeft = -(halfMonitor - EdgeSafetyMarginDip - halfShell);
        if (maxRight < minLeft)
        {
            double mid = (minLeft + maxRight) / 2.0;
            return (mid, mid);
        }

        return (minLeft, maxRight);
    }

    public static double ClampDockOffset(
        double desiredOffsetDip,
        double monitorWidthDip,
        double shellWidthDip,
        double captionReservedDip = CaptionButtonsReservedDip)
    {
        var (minLeft, maxRight) = ComputeSafeDockBounds(monitorWidthDip, shellWidthDip, captionReservedDip);
        return Math.Clamp(desiredOffsetDip, minLeft, maxRight);
    }

    public static bool CheckTopCenterOcclusion(
        LayoutRect foregroundBounds,
        LayoutRect monitorWorkArea,
        uint dpi,
        double topBandDip = DefaultOcclusionBandDip,
        double centerHalfWidthDip = 180)
    {
        if (foregroundBounds.Width <= 0 || foregroundBounds.Height <= 0 || monitorWorkArea.Width <= 0)
        {
            return false;
        }

        int topBandPx = LayoutScale.ToPixels(topBandDip, dpi);
        int centerHalfPx = LayoutScale.ToPixels(centerHalfWidthDip, dpi);
        int centerX = monitorWorkArea.Left + monitorWorkArea.Width / 2;
        var islandBand = new LayoutRect(
            centerX - centerHalfPx,
            monitorWorkArea.Top,
            centerHalfPx * 2,
            topBandPx);

        return foregroundBounds.Left < islandBand.Right &&
            foregroundBounds.Right > islandBand.Left &&
            foregroundBounds.Top < islandBand.Bottom &&
            foregroundBounds.Bottom > islandBand.Top;
    }

    public static bool IsBorderlessFullscreen(LayoutRect foregroundBounds, LayoutRect monitorBounds)
    {
        if (foregroundBounds.Width <= 0 || foregroundBounds.Height <= 0 || monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
        {
            return false;
        }

        const int tolerancePx = 2;
        return foregroundBounds.Left <= monitorBounds.Left + tolerancePx &&
            foregroundBounds.Top <= monitorBounds.Top + tolerancePx &&
            foregroundBounds.Right >= monitorBounds.Right - tolerancePx &&
            foregroundBounds.Bottom >= monitorBounds.Bottom - tolerancePx;
    }

    public static IslandHostPlacement Evaluate(in IslandOcclusionInput input)
    {
        bool ghostPass = (input.IsAltHeld && input.EnableAltClickThrough) || input.IsTransientGhost;

        if (input.IsDragOver)
        {
            return new IslandHostPlacement(
                Visible: true,
                ShowGrip: false,
                ClickThrough: false,
                GhostPassThrough: false,
                CenterOffsetDip: 0,
                TargetOpacity: 1f,
                IsDockDraggable: false,
                DiagnosticLabel: "Desktop (Drop Target)");
        }

        if (input.ForegroundState == ForegroundOcclusionState.FullscreenQuiet && input.QuietInFullscreen)
        {
            if (input.IsSummaryOpen || input.IsDwellPeek)
            {
                return new IslandHostPlacement(
                    Visible: true,
                    ShowGrip: false,
                    ClickThrough: ghostPass,
                    GhostPassThrough: ghostPass,
                    CenterOffsetDip: 0,
                    TargetOpacity: ghostPass ? 0.20f : 1f,
                    IsDockDraggable: false,
                    DiagnosticLabel: "Fullscreen Quiet (Peek)");
            }

            return new IslandHostPlacement(
                Visible: false,
                ShowGrip: false,
                ClickThrough: true,
                GhostPassThrough: false,
                CenterOffsetDip: 0,
                TargetOpacity: 0f,
                IsDockDraggable: false,
                DiagnosticLabel: "Fullscreen Quiet");
        }

        if (input.ForegroundState == ForegroundOcclusionState.TopOccluded)
        {
            if (input.HasTransient || input.IsSummaryOpen)
            {
                return new IslandHostPlacement(
                    Visible: true,
                    ShowGrip: false,
                    ClickThrough: ghostPass,
                    GhostPassThrough: ghostPass,
                    CenterOffsetDip: 0,
                    TargetOpacity: ghostPass ? 0.20f : 1f,
                    IsDockDraggable: false,
                    DiagnosticLabel: "Top Occluded (Transient)");
            }

            if (input.Strategy == IslandAvoidanceStrategy.AutoHideGrip)
            {
                if (input.IsDwellPeek || input.IsExpanded)
                {
                    return new IslandHostPlacement(
                        Visible: true,
                        ShowGrip: false,
                        ClickThrough: ghostPass,
                        GhostPassThrough: ghostPass,
                        CenterOffsetDip: 0,
                        TargetOpacity: ghostPass ? 0.20f : 1f,
                        IsDockDraggable: false,
                        DiagnosticLabel: "Top Occluded (Dwell Open)");
                }

                return new IslandHostPlacement(
                    Visible: false,
                    ShowGrip: true,
                    ClickThrough: true,
                    GhostPassThrough: false,
                    CenterOffsetDip: 0,
                    TargetOpacity: 0f,
                    IsDockDraggable: false,
                    DiagnosticLabel: "Top Occluded (Grip)");
            }

            double clampedX = ClampDockOffset(input.DockOffsetDip, input.MonitorWidthDip, input.ShellWidthDip);
            return new IslandHostPlacement(
                Visible: true,
                ShowGrip: false,
                ClickThrough: ghostPass,
                GhostPassThrough: ghostPass,
                CenterOffsetDip: clampedX,
                TargetOpacity: ghostPass ? 0.20f : 1f,
                IsDockDraggable: !input.IsExpanded && !input.HasTransient,
                DiagnosticLabel: "Top Occluded (Safe Dock)");
        }

        return new IslandHostPlacement(
            Visible: true,
            ShowGrip: false,
            ClickThrough: ghostPass,
            GhostPassThrough: ghostPass,
            CenterOffsetDip: 0,
            TargetOpacity: ghostPass ? 0.20f : 1f,
            IsDockDraggable: false,
            DiagnosticLabel: "Desktop (Safe)");
    }
}

public sealed class IslandDwellTracker
{
    private long _enteredTickMs;
    private bool _charging;

    public bool IsCharging => _charging;
    public int ElapsedMs { get; private set; }
    public float Progress { get; private set; }

    public bool Update(bool inEdgeZone, bool canCharge, long nowMs, int thresholdMs)
    {
        int clampedThreshold = Math.Clamp(thresholdMs, 50, 1000);
        if (!canCharge || !inEdgeZone)
        {
            Reset();
            return false;
        }

        if (!_charging)
        {
            _charging = true;
            _enteredTickMs = nowMs;
            ElapsedMs = 0;
            Progress = 0f;
            return false;
        }

        long elapsed = Math.Max(0, nowMs - _enteredTickMs);
        ElapsedMs = (int)Math.Min(clampedThreshold, elapsed);
        Progress = Math.Clamp((float)elapsed / clampedThreshold, 0f, 1f);
        if (elapsed >= clampedThreshold)
        {
            Reset();
            return true;
        }

        return false;
    }

    public void Reset()
    {
        _charging = false;
        _enteredTickMs = 0;
        ElapsedMs = 0;
        Progress = 0f;
    }
}
