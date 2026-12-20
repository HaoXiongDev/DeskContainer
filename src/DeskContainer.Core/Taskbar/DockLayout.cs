namespace DeskContainer.Core;

public readonly record struct DockLayout(LayoutRect Start, LayoutRect Apps, LayoutRect Status, LayoutRect Handle,
    int Slot, int Capacity)
{
    public const int BarHeightDip = 48;
    public const int BottomOffsetDip = 0;
    public const int IconSizeDip = 26;
    public const int IconGapDip = 16;
    public const int SlotDip = IconSizeDip + IconGapDip;
    public const int AppsPaddingXDip = 14;
    public const int CornerRadiusDip = 8;
    public const int StartWidthDip = 96;
    public const int StatusWidthDip = 212;

    public static DockLayout Create(LayoutRect screen, uint dpi, int count)
    {
        int Px(int value) => (int)Math.Round(value * dpi / 96d);
        int margin = Px(12), bottom = screen.Bottom - Px(BottomOffsetDip);
        int height = Px(BarHeightDip), slot = Px(SlotDip);
        int extraWidth = 2 * Px(AppsPaddingXDip - IconGapDip / 2); // symmetric even padding at every DPI
        var handle = new LayoutRect(screen.Center.X - Px(124) / 2, screen.Bottom - Px(18), Px(124), Px(18));
        var start = new LayoutRect(screen.Left + margin, bottom - height, Px(StartWidthDip), height);
        var status = new LayoutRect(screen.Right - margin - Px(StatusWidthDip), bottom - height, Px(StatusWidthDip), height);
        int room = Math.Min(2 * (status.Left - screen.Center.X), status.Left - start.Right) - 2 * margin;
        if (room < 3 * slot) room = status.Left - start.Right - 2 * margin;
        int capacity = (room - extraWidth) / slot;
        if (capacity < 2 || screen.Height < Px(200)) throw new InvalidOperationException("屏幕空间不足，保留系统任务栏。");
        int width = Math.Min(capacity, Math.Max(count, 1)) * slot + extraWidth;
        int x = Math.Clamp(screen.Center.X - width / 2, start.Right + margin, status.Left - margin - width);
        return new(start, new(x, bottom - height, width, height), status, handle, slot, capacity);
    }

    public static int SlotIndex(int x, int width, int slot, int visible)
    {
        int offset = x - (width - visible * slot) / 2;
        return offset >= 0 && offset < visible * slot ? offset / slot : -1;
    }
}

// Analytical damped harmonic oscillator matching spring(mass: 1, stiffness: 80, damping: 15).
public sealed class DockSpring
{
    private const double Stiffness = 80d;
    private const double Damping = 15d;
    private const double Mass = 1d;
    private readonly double _omega0 = Math.Sqrt(Stiffness / Mass);
    private readonly double _zeta = Damping / (2d * Math.Sqrt(Stiffness * Mass));
    private double _velocity;
    public double Value { get; private set; }

    public bool Step(double target, double seconds)
    {
        if (seconds <= 0) return Math.Abs(Value - target) > .001 || Math.Abs(_velocity) > .01;
        double offset = Value - target;
        double decay = Math.Exp(-_zeta * _omega0 * seconds);
        if (_zeta < 1d)
        {
            double omegaD = _omega0 * Math.Sqrt(1d - _zeta * _zeta);
            double c1 = offset;
            double c2 = (_velocity + _zeta * _omega0 * offset) / omegaD;
            double cos = Math.Cos(omegaD * seconds);
            double sin = Math.Sin(omegaD * seconds);
            Value = target + decay * (c1 * cos + c2 * sin);
            _velocity = decay * ((c2 * omegaD - _zeta * _omega0 * c1) * cos -
                (c1 * omegaD + _zeta * _omega0 * c2) * sin);
        }
        else
        {
            double rate = _velocity + _omega0 * offset;
            Value = target + (offset + rate * seconds) * decay;
            _velocity = (_velocity - _omega0 * rate * seconds) * decay;
        }
        if (Math.Abs(Value - target) > .001 || Math.Abs(_velocity) > .01) return true;
        Value = target;
        _velocity = 0;
        return false;
    }
}
