using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Renders the click-through bottom-centered anti-misclick dwell charging hairline
// (240 x 3 DIP track with luminous gradient fill and soft halo, 160ms opacity fade).
internal sealed class DockDwellGlow : IDisposable
{
    private const int BarWidthDip = 240;
    private const int BarHeightDip = 3;
    private const int PadXDip = 12;
    private const int PadTopDip = 12;
    private const int PadBottomDip = 3;
    private const double FadeSeconds = 0.16d;

    private readonly LayeredSnapshotWindow _window;
    private readonly Win32.Rect _bounds;
    private readonly int _barLeft;
    private readonly int _barTop;
    private readonly int _barWidth;
    private readonly int _barHeight;
    private readonly byte[] _trackPixels;
    private readonly byte[] _fillPixels;
    private readonly byte[] _framePixels;
    private readonly float _scale;
    private double _opacity;
    private double _lastProgress = -1d;
    private bool _visible;

    internal DockDwellGlow(LayoutRect screen, uint dpi, Action<Exception> failure)
    {
        _scale = dpi / 96f;
        int Px(int value) => (int)Math.Round(value * _scale);
        _barWidth = Px(BarWidthDip);
        _barHeight = Math.Max(2, Px(BarHeightDip));
        int padX = Px(PadXDip);
        int padTop = Px(PadTopDip);
        int padBottom = Px(PadBottomDip);
        int totalWidth = _barWidth + padX * 2;
        int totalHeight = _barHeight + padTop + padBottom;
        _barLeft = padX;
        _barTop = padTop;
        _bounds = new(screen.Center.X - totalWidth / 2, screen.Bottom - totalHeight, totalWidth, totalHeight);
        _window = new(failure);
        _trackPixels = RenderTrack(totalWidth, totalHeight);
        _fillPixels = RenderFill(totalWidth, totalHeight);
        _framePixels = new byte[_trackPixels.Length];
    }

    internal bool Update(bool active, double progress, double seconds, bool animationsEnabled)
    {
        double target = active ? 1d : 0d;
        if (!animationsEnabled)
        {
            _opacity = target;
        }
        else if (Math.Abs(_opacity - target) > 0.001d)
        {
            double step = Math.Clamp(seconds, 0d, 0.05d) / FadeSeconds;
            _opacity = _opacity < target ? Math.Min(target, _opacity + step) : Math.Max(target, _opacity - step);
        }
        else
        {
            _opacity = target;
        }

        if (_opacity <= 0.005d)
        {
            if (_visible)
            {
                _window.Hide();
                _visible = false;
                _lastProgress = -1d;
            }
            return false;
        }

        double clampedProgress = active ? Math.Clamp(progress, 0d, 1d) : Math.Max(0d, _lastProgress);
        if (!_visible || Math.Abs(clampedProgress - _lastProgress) > 0.002d)
        {
            ComposeFrame(clampedProgress);
            _lastProgress = clampedProgress;
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(_opacity * 255d), 0, 255);
        _window.Show(0, _bounds, _framePixels, alpha);
        if (!_visible)
            Win32.SetWindowPos(_window.Handle, -1, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, 0x0050u);
        _visible = true;
        return Math.Abs(_opacity - target) > 0.001d;
    }

    internal void Hide()
    {
        _opacity = 0d;
        _lastProgress = -1d;
        if (_visible)
        {
            _window.Hide();
            _visible = false;
        }
    }

    private void ComposeFrame(double progress)
    {
        int totalWidth = _bounds.Width;
        int totalHeight = _bounds.Height;
        int fillRight = _barLeft + (int)Math.Round(_barWidth * progress);
        int haloRight = Math.Min(totalWidth, fillRight + (int)Math.Round(10 * _scale));
        Array.Copy(_trackPixels, _framePixels, _trackPixels.Length);
        if (progress <= 0.001d) return;

        for (int y = 0; y < totalHeight; y++)
        {
            int row = y * totalWidth * 4;
            for (int x = 0; x < haloRight; x++)
            {
                int i = row + x * 4;
                int fa = _fillPixels[i + 3];
                if (fa == 0) continue;
                float mask = x <= fillRight ? 1f : Math.Clamp(1f - (x - fillRight) / Math.Max(1f, 10f * _scale), 0f, 1f);
                if (mask <= 0f) continue;
                int a = (int)MathF.Round(fa * mask);
                int inv = 255 - a;
                _framePixels[i] = (byte)Math.Min(255, (int)MathF.Round(_fillPixels[i] * mask) + (_framePixels[i] * inv + 127) / 255);
                _framePixels[i + 1] = (byte)Math.Min(255, (int)MathF.Round(_fillPixels[i + 1] * mask) + (_framePixels[i + 1] * inv + 127) / 255);
                _framePixels[i + 2] = (byte)Math.Min(255, (int)MathF.Round(_fillPixels[i + 2] * mask) + (_framePixels[i + 2] * inv + 127) / 255);
                _framePixels[i + 3] = (byte)Math.Min(255, a + (_framePixels[i + 3] * inv + 127) / 255);
            }
        }
    }

    private byte[] RenderTrack(int width, int height) =>
        CompositionInk.RenderPixels(width, height, ink =>
            ink.FillRoundedF(_barLeft, _barTop, _barWidth, _barHeight, _barHeight / 2f, 0x24FFFFFFu));

    private byte[] RenderFill(int width, int height)
    {
        float radius = _barHeight / 2f;
        float glowExpand = 4f * _scale;
        return CompositionInk.RenderPixels(width, height, ink =>
        {
            // Soft outer halo matching box-shadow: 0 0 12px rgba(138, 200, 255, 0.9)
            ink.FillRoundedF(_barLeft - glowExpand, _barTop - glowExpand,
                _barWidth + glowExpand * 2f, _barHeight + glowExpand * 2f,
                radius + glowExpand, 0x288AC8FFu);
            ink.FillRoundedF(_barLeft - glowExpand * 0.5f, _barTop - glowExpand * 0.5f,
                _barWidth + glowExpand, _barHeight + glowExpand,
                radius + glowExpand * 0.5f, 0x558AC8FFu);
            // Crisp core gradient: soft blue edges -> luminous white center
            ink.FillRoundedF(_barLeft, _barTop, _barWidth, _barHeight, radius, 0xD888C6FFu);
            ink.FillRoundedF(_barLeft + _barWidth * 0.2f, _barTop, _barWidth * 0.6f, _barHeight, radius, 0xFFFFFFFFu);
        });
    }

    public void Dispose()
    {
        Hide();
        _window.Dispose();
    }
}
