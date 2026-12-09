using DeskContainer.Core;

namespace DeskContainer.App;

internal struct EdgeGlowFade
{
    private const int DurationMs = 140;
    private const int PulseMs = 300;
    private const int PeakMs = 95;
    private const int RestIntensity = 62;
    private EdgeGlow? _edge;
    private long? _fadeStarted;
    private long _pulseStarted;
    private int _pulseFrom;

    public bool IsFading => _fadeStarted.HasValue;
    public bool NeedsFrames(long now) => IsFading || (_edge is { Snapped: true } && now - _pulseStarted < PulseMs);

    public bool Set(EdgeGlow? edge, long now)
    {
        if (edge is { } next)
        {
            if (_edge == edge && !IsFading) return false;
            bool sameEdge = _edge is { } old && old.Partner == next.Partner && old.Side == next.Side;
            if (next.Snapped && (!sameEdge || _edge is not { Snapped: true } || IsFading))
            {
                _pulseStarted = now;
                _pulseFrom = sameEdge ? Math.Min(Sample(now)?.Intensity ?? RestIntensity, 85) : RestIntensity;
            }
            _edge = edge;
            _fadeStarted = null;
            return true;
        }

        if (_edge is null || IsFading) return false;
        _edge = Sample(now);
        _fadeStarted = now;
        return true;
    }

    public EdgeGlow? Sample(long now)
    {
        if (_edge is not { } edge) return null;
        if (_fadeStarted is not { } start)
        {
            if (!edge.Snapped) return edge;
            long elapsed = Math.Max(0, now - _pulseStarted);
            int intensity = elapsed < PeakMs
                ? Ease(_pulseFrom, edge.Intensity, (double)elapsed / PeakMs)
                : Ease(edge.Intensity, RestIntensity, (double)(elapsed - PeakMs) / (PulseMs - PeakMs));
            return edge with { Intensity = intensity };
        }
        long remaining = DurationMs - (now - start);
        if (remaining > 0) return edge with { Intensity = (int)(edge.Intensity * remaining / DurationMs) };
        _edge = null;
        _fadeStarted = null;
        return null;
    }

    private static int Ease(int from, int to, double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        return (int)Math.Round(from + (to - from) * t * t * (3 - 2 * t));
    }
}
