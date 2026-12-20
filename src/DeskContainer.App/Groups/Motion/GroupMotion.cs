namespace DeskContainer.App;

// Cubic Hermite interpolation with a stationary end and a continuous starting velocity.
internal struct GroupMotion(float value)
{
    public const float Feedback = 0.083f, Fast = 0.167f, Normal = 0.250f;
    private float _start, _tangent, _elapsed, _duration;
    public float Value { get; private set; } = value;
    public float Target { get; private set; } = value;
    public float Velocity { get; private set; }
    public readonly bool IsMoving => _elapsed < _duration;

    public void Retarget(float target, float duration = Fast)
    {
        if (Target == target) return;
        _start = Value;
        _tangent = IsMoving ? Velocity * duration : (target - Value) * 2;
        Target = target;
        _elapsed = 0;
        _duration = duration;
    }

    public void Settle()
    {
        Value = Target;
        Velocity = 0;
        _elapsed = _duration;
    }

    public void Advance(float seconds)
    {
        if (!IsMoving) return;
        _elapsed += Math.Max(0, seconds);
        if (_elapsed >= _duration)
        {
            Settle();
            return;
        }
        float t = _elapsed / _duration;
        float remaining = 1 - t;
        float delta = Target - _start;
        Value = _start + delta * t * t * (3 - 2 * t) + _tangent * t * remaining * remaining;
        Velocity = remaining * (6 * delta * t + _tangent * (1 - 3 * t)) / _duration;
    }
}
