namespace DeskContainer.App;

internal struct GroupSpring(float value)
{
    public float Value { get; private set; } = value;
    public float Velocity { get; private set; }
    public float Target { get; private set; } = value;
    public readonly bool IsMoving => Value != Target || Velocity != 0;

    public void Retarget(float target) => Target = target;

    public void Kick(float velocity) => Velocity += velocity;

    public void Settle()
    {
        Value = Target;
        Velocity = 0;
    }

    public void Advance(float seconds, float response, float dampingRatio)
    {
        if (!IsMoving) return;
        float dt = Math.Clamp(seconds, 0, 0.033f);
        // Closed-form underdamped solution, evaluated from the current displacement and velocity.
        float omega = 2 * MathF.PI / response;
        float decay = dampingRatio * omega;
        float frequency = omega * MathF.Sqrt(1 - dampingRatio * dampingRatio);
        float displacement = Value - Target;
        float sineCoefficient = (Velocity + decay * displacement) / frequency;
        float attenuation = MathF.Exp(-decay * dt);
        var (sine, cosine) = MathF.SinCos(frequency * dt);
        float wave = displacement * cosine + sineCoefficient * sine;
        Value = Target + attenuation * wave;
        Velocity = attenuation * (frequency * (sineCoefficient * cosine - displacement * sine) - decay * wave);
        if (MathF.Abs(Value - Target) < 0.001f && MathF.Abs(Velocity) < 0.02f) Settle();
    }
}
