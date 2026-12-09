namespace DeskContainer.App;

// Analytic damped spring in seconds. Retargeting preserves the presented value and velocity.
internal sealed class DockSpring(double value = 0)
{
    public double Value { get; private set; } = value;
    public double Velocity { get; private set; }

    public void Reset(double value, double velocity = 0)
    {
        Value = value;
        Velocity = velocity;
    }

    public bool Step(double target, double elapsed, double frequency, double damping = 1)
    {
        double distance = Value - target;
        double decay = damping * frequency;
        double attenuation = Math.Exp(-decay * elapsed);
        if (damping == 1)
        {
            double slope = Velocity + decay * distance;
            Value = target + (distance + slope * elapsed) * attenuation;
            Velocity = (Velocity - decay * slope * elapsed) * attenuation;
        }
        else
        {
            double omega = frequency * Math.Sqrt(1 - damping * damping);
            double phase = omega * elapsed;
            double sine = Math.Sin(phase);
            double cosine = Math.Cos(phase);
            double slope = (Velocity + decay * distance) / omega;
            double offset = distance * cosine + slope * sine;
            Value = target + attenuation * offset;
            Velocity = attenuation * (omega * (slope * cosine - distance * sine) - decay * offset);
        }

        if (Math.Abs(Value - target) > 0.025 || Math.Abs(Velocity) > 0.3) return true;
        Reset(target);
        return false;
    }
}
