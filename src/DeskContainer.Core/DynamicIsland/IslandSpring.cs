namespace DeskContainer.Core.DynamicIsland;

// Mirrors the Apple-style spring solver used by the reference motion prototype:
// response/damping-fraction parameters, semi-implicit Euler sub-steps and
// interruptible velocity-preserving retargeting.
public struct IslandSpring
{
    private const float MaxSubStepSeconds = 1f / 240f;

    private float _value;
    private float _velocity;
    private float _target;
    private float _response;
    private float _dampingFraction;
    private readonly float _precision;

    public IslandSpring(float initialValue, float response, float dampingFraction, float precision)
    {
        _value = initialValue;
        _velocity = 0f;
        _target = initialValue;
        _response = response;
        _dampingFraction = dampingFraction;
        _precision = precision;
    }

    public readonly float Value => _value;
    public readonly float Velocity => _velocity;
    public readonly float Target => _target;

    public readonly bool IsSettled =>
        MathF.Abs(_target - _value) < _precision &&
        MathF.Abs(_velocity) < _precision * 4f;

    public void SetTarget(float target) => _target = target;

    public void Snap(float value)
    {
        _value = value;
        _target = value;
        _velocity = 0f;
    }

    public void Impulse(float deltaVelocity) => _velocity += deltaVelocity;

    public bool Advance(float deltaSeconds)
    {
        if (IsSettled)
        {
            _value = _target;
            _velocity = 0f;
            return false;
        }

        if (deltaSeconds <= 0f)
        {
            return true;
        }

        float omega = 2f * MathF.PI / MathF.Max(0.08f, _response);
        float stiffness = omega * omega;
        float damping = 2f * _dampingFraction * omega;
        float remaining = deltaSeconds;
        while (remaining > 0f)
        {
            float h = MathF.Min(remaining, MaxSubStepSeconds);
            float force = -stiffness * (_value - _target) - damping * _velocity;
            _velocity += force * h;
            _value += _velocity * h;
            remaining -= h;
        }

        return true;
    }
}
