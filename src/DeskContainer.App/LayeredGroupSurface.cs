using System.ComponentModel;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class LayeredGroupSurface : IDisposable
{
    private Dib? _background, _black, _white;
    private Dib? _glyphs;
    private byte[] _horizontalShadow = [], _shadow = [], _shadowFalloff = [];
    private uint _shadowDpi;
    private (int Width, int Height, int Radius, int Border) _geometry;
    private (int Left, int Right)[] _outer = [], _inner = [];

    public bool Render(nint window, int width, int height, int radius, int border, int transparency,
        uint dpi, bool light, Action<nint> drawBackground, Action<nint, bool> drawContent, Win32.Point? position = null)
    {
        if (_background is null || _geometry.Width != width || _geometry.Height != height)
        {
            var replacement = new Dib(width, height);
            Dispose();
            _background = replacement;
            _geometry = default;
        }
        if (_geometry != (width, height, radius, border))
        {
            _outer = Shape(0, radius);
            _inner = Shape(border, Math.Max(0, radius - border));
            _geometry = (width, height, radius, border);
        }

        drawBackground(_background.Dc);
        int shadowOpacity = (int)Math.Round(255 * GroupAppearanceSettings.GetTextShadowOpacity(transparency));
        if (transparency == 0)
        {
            ClearShadowBuffers();
            drawContent(_background.Dc, false);
        }
        else
        {
            _black ??= new Dib(width, height);
            _white ??= new Dib(width, height);
            _black.Pixels.Clear();
            _white.Pixels.Fill(0xFFFFFF);
            drawContent(_black.Dc, false);
            drawContent(_white.Dc, false);
            if (shadowOpacity != 0)
            {
                _glyphs ??= new Dib(width, height);
                _glyphs.Pixels.Clear();
                drawContent(_glyphs.Dc, true);
            }
        }
        Win32.GdiFlush();
        if (shadowOpacity != 0)
        {
            if (_shadowDpi != dpi)
            {
                _shadowFalloff = TextShadowMask.CreateFalloff(dpi);
                _shadowDpi = dpi;
            }
            int length = checked(width * height);
            if (_shadow.Length != length)
            {
                _horizontalShadow = new byte[length];
                _shadow = new byte[length];
            }
            TextShadowMask.Build(_glyphs!.Pixels, _horizontalShadow, _shadow, width, height, _shadowFalloff);
        }

        // User32 routes through alpha-zero pixels. Reserve the smallest nonzero value for hit testing.
        int backgroundAlpha = Math.Max(1, GroupAppearanceSettings.GetBackgroundAlpha(transparency));
        Span<uint> pixels = _background.Pixels;
        for (int y = 0; y < height; y++)
        {
            var outer = _outer[y];
            var inner = _inner[y];
            var row = pixels.Slice(y * width, width);
            row[..outer.Left].Clear();
            row[outer.Right..].Clear();
            if (transparency == 0)
            {
                for (int x = outer.Left; x < outer.Right; x++) row[x] |= 0xFF000000;
                continue;
            }

            var black = _black!.Pixels.Slice(y * width, width);
            var white = _white!.Pixels.Slice(y * width, width);
            ReadOnlySpan<byte> shadow = shadowOpacity == 0 ? default : _shadow.AsSpan(y * width, width);
            for (int x = outer.Left; x < outer.Right; x++)
            {
                int shadowAlpha = shadow.IsEmpty ? 0 : (shadow[x] * shadowOpacity + 127) / 255;
                row[x] = Composite(row[x], black[x], white[x],
                    x >= inner.Left && x < inner.Right ? backgroundAlpha : 255, shadowAlpha, light);
            }
        }
        return Win32.PresentArgbWindow(window, _background.Dc, width, height, position);

        (int Left, int Right)[] Shape(int inset, int rounding)
        {
            var rows = new (int Left, int Right)[height];
            if (inset * 2 >= width || inset * 2 >= height) return rows;
            nint region = rounding > 0 ? Win32.CreateRoundRectRgn(inset, inset, width - inset, height - inset,
                2 * rounding, 2 * rounding) : 0;
            try
            {
                for (int y = inset; y < height - inset; y++)
                {
                    int left = inset, right = width - inset;
                    if (region != 0 && (y < inset + rounding || y >= height - inset - rounding))
                    {
                        while (left < right && Win32.PtInRegion(region, left, y) == 0) left++;
                        while (right > left && Win32.PtInRegion(region, right - 1, y) == 0) right--;
                    }
                    rows[y] = (left, right);
                }
            }
            finally { if (region != 0) Win32.DeleteObject(region); }
            return rows;
        }
    }

    internal static byte[] BuildCornerCoverage(int radius)
    {
        const int samples = 8;
        var corner = new byte[radius * radius];
        // Sample vertical positions and integrate the covered width of each pixel.
        Span<double> boundaries = stackalloc double[samples];
        for (int y = 0; y < radius; y++)
        {
            for (int sample = 0; sample < samples; sample++)
            {
                double distance = radius - y - (sample + 0.5) / samples;
                boundaries[sample] = radius - Math.Sqrt(radius * (double)radius - distance * distance);
            }
            for (int x = 0; x < radius; x++)
            {
                double coverage = 0;
                foreach (double boundary in boundaries) coverage += Math.Clamp(x + 1 - boundary, 0, 1);
                corner[y * radius + x] = (byte)Math.Round(255 * coverage / samples);
            }
        }
        return corner;
    }

    internal static uint BlendCoverage(uint body, int bodyCoverage, uint border, int borderCoverage)
    {
        return Channel(0) | Channel(8) | Channel(16) | Channel(24);

        uint Channel(int shift) => (uint)(((body >> shift & 255) * bodyCoverage +
            (border >> shift & 255) * borderCoverage + 127) / 255) << shift;
    }

    internal static uint Composite(uint background, uint black, uint white, int backgroundAlpha,
        int shadowAlpha = 0, bool whiteShadow = false)
    {
        if (shadowAlpha == 0 && (black & 0xFFFFFF) == 0 && (white & 0xFFFFFF) == 0xFFFFFF)
        {
            uint alpha = (uint)backgroundAlpha;
            return (alpha << 24) | ((((background >> 16 & 255) * alpha + 127) / 255) << 16) |
                ((((background >> 8 & 255) * alpha + 127) / 255) << 8) | ((background & 255) * alpha + 127) / 255;
        }
        // GDI does not set alpha for every primitive. The difference between the same content
        // drawn on black and white gives its coverage, and black contains premultiplied RGB.
        int r = (int)(black & 255), g = (int)(black >> 8 & 255), b = (int)(black >> 16 & 255);
        int uncovered = Math.Clamp(Math.Min((int)(white & 255) - r,
            Math.Min((int)(white >> 8 & 255) - g, (int)(white >> 16 & 255) - b)), 0, 255);
        int shadow = (shadowAlpha * uncovered + 127) / 255;
        int backdrop = (backgroundAlpha * (uncovered - shadow) + 127) / 255;
        int a = 255 - uncovered + shadow + backdrop;
        return (uint)(a << 24) | Channel(b, 16) | Channel(g, 8) | Channel(r, 0);

        uint Channel(int foreground, int shift) =>
            (uint)Math.Min(a, foreground + (whiteShadow ? shadow : 0)
                + ((int)(background >> shift & 255) * backdrop + 127) / 255) << shift;
    }

    public void Dispose()
    {
        _background?.Dispose();
        _black?.Dispose();
        _white?.Dispose();
        _background = _black = _white = null;
        ClearShadowBuffers();
    }

    private void ClearShadowBuffers()
    {
        _glyphs?.Dispose();
        _glyphs = null;
        _horizontalShadow = _shadow = [];
    }

    private sealed unsafe class Dib : IDisposable
    {
        private readonly nint _bitmap, _previous, _bits;
        private readonly int _length;
        public nint Dc { get; }
        public Span<uint> Pixels => new((void*)_bits, _length);

        public Dib(int width, int height)
        {
            _length = checked(width * height);
            Dc = Win32.CreateCompatibleDc(0);
            if (Dc == 0) throw new Win32Exception("无法创建设备上下文。");
            _bitmap = Win32.CreateArgbBitmap(Dc, width, height, out _bits);
            if (_bitmap == 0)
            {
                Win32.DeleteDc(Dc);
                throw new Win32Exception("无法创建分组绘制缓冲。");
            }
            _previous = Win32.SelectObject(Dc, _bitmap);
        }

        public void Dispose()
        {
            Win32.SelectObject(Dc, _previous);
            Win32.DeleteObject(_bitmap);
            Win32.DeleteDc(Dc);
        }
    }
}
