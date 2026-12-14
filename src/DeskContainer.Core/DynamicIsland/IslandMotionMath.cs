namespace DeskContainer.Core.DynamicIsland;

public enum IslandEaseKind
{
    Linear,
    FluentDecelerate,
    FluentAccelerate,
    AppleSpring,
    Smooth,
}

public static class IslandMotionMath
{
    public const float EnterDurationSeconds = 0.220f;
    public const float ExitDurationSeconds = 0.120f;
    public const float FastFadeDurationSeconds = 0.150f;
    public const float DockSpringResponseSeconds = 0.260f;

    public static float Evaluate(IslandEaseKind kind, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        return kind switch
        {
            IslandEaseKind.Linear => clamped,
            IslandEaseKind.FluentDecelerate => CubicBezier(0.1f, 0.9f, 0.2f, 1.0f, clamped),
            IslandEaseKind.FluentAccelerate => CubicBezier(0.7f, 0.0f, 1.0f, 0.5f, clamped),
            IslandEaseKind.AppleSpring => SampleCurve(0.32f, 1.30f, 0.44f, 1f, clamped),
            IslandEaseKind.Smooth => CubicBezier(0.22f, 1f, 0.36f, 1f, clamped),
            _ => clamped,
        };
    }

    public static float CubicBezier(float x1, float y1, float x2, float y2, float x) =>
        Math.Clamp(SampleCurve(x1, y1, x2, y2, x), 0f, 1f);

    private static float SampleCurve(float x1, float y1, float x2, float y2, float x)
    {
        if (x <= 0f) return 0f;
        if (x >= 1f) return 1f;

        float u = x;
        for (int i = 0; i < 6; i++)
        {
            float currentX = SampleBezier(x1, x2, u) - x;
            float slope = SampleBezierDerivative(x1, x2, u);
            if (MathF.Abs(currentX) < 1e-5f || MathF.Abs(slope) < 1e-6f)
            {
                break;
            }

            u = Math.Clamp(u - currentX / slope, 0f, 1f);
        }

        return SampleBezier(y1, y2, u);
    }

    public static float Rubberband(float overshoot, float dimension, float constant = 0.55f)
    {
        if (dimension <= 0f || overshoot == 0f)
        {
            return 0f;
        }

        return overshoot * dimension * constant / (dimension + constant * MathF.Abs(overshoot));
    }

    private static float SampleBezier(float p1, float p2, float t)
    {
        float inv = 1f - t;
        return 3f * inv * inv * t * p1 + 3f * inv * t * t * p2 + t * t * t;
    }

    private static float SampleBezierDerivative(float p1, float p2, float t)
    {
        float inv = 1f - t;
        return 3f * inv * inv * p1 + 6f * inv * t * (p2 - p1) + 3f * t * t * (1f - p2);
    }
}

public struct InterruptibleTween(float initialValue)
{
    private float _start = initialValue;
    private float _elapsed;
    private float _duration;
    private IslandEaseKind _ease;

    public float Value { get; private set; } = initialValue;
    public float Target { get; private set; } = initialValue;
    public readonly bool IsRunning => _duration > 0f && _elapsed < _duration;

    public void Snap(float value)
    {
        Value = value;
        Target = value;
        _start = value;
        _elapsed = 0f;
        _duration = 0f;
    }

    public void Retarget(float target, float durationSeconds, IslandEaseKind ease, bool reducedMotion = false)
    {
        if (reducedMotion || durationSeconds <= 0.001f)
        {
            Snap(target);
            return;
        }

        if (MathF.Abs(Target - target) < 0.0005f && (IsRunning || MathF.Abs(Value - target) < 0.0005f))
        {
            return;
        }

        Target = target;
        _start = Value;
        _elapsed = 0f;
        _duration = durationSeconds;
        _ease = ease;
    }

    public void Advance(float deltaSeconds)
    {
        if (!IsRunning)
        {
            return;
        }

        _elapsed = MathF.Min(_duration, _elapsed + Math.Clamp(deltaSeconds, 0f, 0.05f));
        float t = _duration <= 0f ? 1f : _elapsed / _duration;
        float eased = IslandMotionMath.Evaluate(_ease, t);
        Value = _start + (Target - _start) * eased;
        if (_elapsed >= _duration)
        {
            Value = Target;
            _duration = 0f;
        }
    }
}

public struct CriticallyDampedSpring(float initialValue)
{
    public float Value { get; private set; } = initialValue;
    public float Velocity { get; private set; }
    public float Target { get; private set; } = initialValue;
    public readonly bool IsMoving => MathF.Abs(Value - Target) > 0.05f || MathF.Abs(Velocity) > 0.5f;

    public void Snap(float value)
    {
        Value = value;
        Target = value;
        Velocity = 0f;
    }

    public void SetCurrentWithVelocity(float value, float velocity)
    {
        Value = value;
        Velocity = velocity;
    }

    public void Retarget(float target) => Target = target;

    public void Advance(float deltaSeconds, float responseSeconds = IslandMotionMath.DockSpringResponseSeconds)
    {
        if (!IsMoving)
        {
            Value = Target;
            Velocity = 0f;
            return;
        }

        float dt = Math.Clamp(deltaSeconds, 0f, 0.033f);
        float omega = 2f * MathF.PI / Math.Max(0.08f, responseSeconds);
        float displacement = Value - Target;
        float exp = MathF.Exp(-omega * dt);
        float nextDisplacement = (displacement + (Velocity + omega * displacement) * dt) * exp;
        float nextVelocity = (Velocity - (Velocity + omega * displacement) * omega * dt) * exp;

        Value = Target + nextDisplacement;
        Velocity = nextVelocity;
        if (!IsMoving)
        {
            Value = Target;
            Velocity = 0f;
        }
    }
}
