namespace DeskContainer.Core;

public enum DockWindowState
{
    Normal,
    Maximized,
    Fullscreen,
}

public readonly record struct DockDodgeFrame(bool TargetVisible, bool IsDwelling, double DwellProgress, bool NeedsFrames);

public static class DockCurves
{
    // Exact solver for CSS cubic-bezier(0.22, 1, 0.36, 1) (prototype --spring-ease).
    public static double SpringEase(double t)
    {
        if (t <= 0d) return 0d;
        if (t >= 1d) return 1d;
        const double x1 = 0.22d, y1 = 1.0d, x2 = 0.36d, y2 = 1.0d;
        double u = t;
        for (int i = 0; i < 6; i++)
        {
            double x = Sample(u, x1, x2) - t;
            double dx = Derivative(u, x1, x2);
            if (Math.Abs(x) < 1e-6d || Math.Abs(dx) < 1e-6d) break;
            u = Math.Clamp(u - x / dx, 0d, 1d);
        }
        return Sample(u, y1, y2);
    }

    private static double Sample(double u, double p1, double p2)
    {
        double inv = 1d - u;
        return 3d * inv * inv * u * p1 + 3d * inv * u * u * p2 + u * u * u;
    }

    private static double Derivative(double u, double p1, double p2)
    {
        double inv = 1d - u;
        return 3d * inv * inv * p1 + 6d * inv * u * (p2 - p1) + 3d * u * u * (1d - p2);
    }
}

// Interruptible non-linear slide motion:
// Uses cubic-bezier(0.22, 1, 0.36, 1) from rest, and switches to a velocity-preserving
// cubic Hermite spline when redirected mid-flight so reversals never jump.
public sealed class DockSlideMotion(double initial = 0d)
{
    public const double EnterSeconds = 0.42d;
    public const double ExitSeconds = 0.32d;

    private double _start = initial;
    private double _tangent;
    private double _elapsed;
    private double _duration;
    private bool _hermite;

    public double Value { get; private set; } = initial;
    public double Target { get; private set; } = initial;
    public double Velocity { get; private set; }
    public bool IsMoving => _elapsed < _duration;

    public void SetImmediate(double value)
    {
        Value = Target = _start = value;
        Velocity = _tangent = 0d;
        _elapsed = _duration = 0d;
        _hermite = false;
    }

    public void Retarget(double target, double? durationSeconds = null)
    {
        if (Math.Abs(Target - target) < 1e-6d && (IsMoving || Math.Abs(Value - target) < 1e-6d))
            return;
        double duration = durationSeconds ?? (target > Value ? EnterSeconds : ExitSeconds);
        bool interrupting = IsMoving;
        _start = Value;
        _hermite = interrupting;
        _tangent = interrupting ? Velocity * duration : 0d;
        Target = target;
        _elapsed = 0d;
        _duration = Math.Max(0.01d, duration);
    }

    public bool Step(double seconds)
    {
        if (!IsMoving) return false;
        double dt = Math.Clamp(seconds, 0d, 0.05d);
        _elapsed += dt;
        if (_elapsed >= _duration)
        {
            Value = Target;
            Velocity = 0d;
            _elapsed = _duration;
            return false;
        }
        double t = _elapsed / _duration;
        double delta = Target - _start;
        if (_hermite)
        {
            double rem = 1d - t;
            Value = _start + delta * t * t * (3d - 2d * t) + _tangent * t * rem * rem;
            Velocity = rem * (6d * delta * t + _tangent * (1d - 3d * t)) / _duration;
        }
        else
        {
            double eased = DockCurves.SpringEase(t);
            const double eps = 0.002d;
            double easedNext = DockCurves.SpringEase(Math.Min(1d, t + eps));
            double easedPrev = DockCurves.SpringEase(Math.Max(0d, t - eps));
            double span = Math.Min(1d, t + eps) - Math.Max(0d, t - eps);
            Value = _start + delta * eased;
            Velocity = delta * (span > 0d ? (easedNext - easedPrev) / span : 0d) / _duration;
        }
        return true;
    }
}

// Per-monitor Apple smart-dodge state machine matching the prototype thresholds:
// - Normal window: always visible.
// - Maximized: dodge off-screen, dwell <= 8 DIP for 220ms to summon.
// - Fullscreen: dodge off-screen, dwell <= 8 DIP for 360ms to summon.
// - Summoned: retract 180ms after pointer moves > 96 DIP above bottom edge (unless held open).
public sealed class DockDodge
{
    public const double DwellEdgeDip = 8d;
    public const double RetractDistanceDip = 96d;
    public const long MaximizedDwellMs = 220;
    public const long FullscreenDwellMs = 360;
    public const long RetractDelayMs = 180;

    private bool _summoned;
    private long? _dwellStartMs;
    private long _dwellDurationMs = MaximizedDwellMs;
    private long? _retractStartMs;

    public bool IsSummoned => _summoned;

    public void Summon()
    {
        _summoned = true;
        _dwellStartMs = null;
        _retractStartMs = null;
    }

    public void Reset()
    {
        _summoned = false;
        _dwellStartMs = null;
        _retractStartMs = null;
    }

    public DockDodgeFrame Update(long nowMs, DockWindowState state, bool pointerOnMonitor,
        double distanceFromBottomDip, bool holdOpen)
    {
        if (state == DockWindowState.Normal)
        {
            Reset();
            return new(TargetVisible: true, IsDwelling: false, DwellProgress: 0d, NeedsFrames: false);
        }

        if (holdOpen)
        {
            Summon();
            return new(TargetVisible: true, IsDwelling: false, DwellProgress: 0d, NeedsFrames: false);
        }

        if (!_summoned)
        {
            if (pointerOnMonitor && distanceFromBottomDip >= 0d && distanceFromBottomDip <= DwellEdgeDip)
            {
                long duration = state == DockWindowState.Fullscreen ? FullscreenDwellMs : MaximizedDwellMs;
                if (_dwellStartMs is null || _dwellDurationMs != duration)
                {
                    _dwellStartMs = nowMs;
                    _dwellDurationMs = duration;
                }
                double progress = Math.Clamp((nowMs - _dwellStartMs.Value) / (double)_dwellDurationMs, 0d, 1d);
                if (progress >= 1d)
                {
                    Summon();
                    return new(TargetVisible: true, IsDwelling: false, DwellProgress: 1d, NeedsFrames: true);
                }
                return new(TargetVisible: false, IsDwelling: true, DwellProgress: progress, NeedsFrames: true);
            }
            _dwellStartMs = null;
            return new(TargetVisible: false, IsDwelling: false, DwellProgress: 0d, NeedsFrames: false);
        }

        if (!pointerOnMonitor || distanceFromBottomDip > RetractDistanceDip)
        {
            _retractStartMs ??= nowMs;
            if (nowMs - _retractStartMs.Value >= RetractDelayMs)
            {
                Reset();
                return new(TargetVisible: false, IsDwelling: false, DwellProgress: 0d, NeedsFrames: true);
            }
            return new(TargetVisible: true, IsDwelling: false, DwellProgress: 0d, NeedsFrames: true);
        }

        _retractStartMs = null;
        return new(TargetVisible: true, IsDwelling: false, DwellProgress: 0d, NeedsFrames: false);
    }
}
