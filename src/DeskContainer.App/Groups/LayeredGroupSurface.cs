using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class LayeredGroupSurface : IDisposable
{
    private GroupBitmap? _background, _black, _white;
    private GroupBitmap? _glyphs;
    private byte[] _horizontalShadow = [], _shadow = [], _shadowFalloff = [];
    private uint _shadowDpi;
    private (int Width, int Height, int Radius, int Border) _geometry;
    private (int Left, int Right)[] _outer = [], _inner = [];

    public bool Render(nint window, int width, int height, int radius, int border, int headerHeight, int transparency,
        uint dpi, bool light, Action<nint> drawBackground, Action<nint, bool> drawContent, Win32.Point? position = null)
    {
        if (_background is null || _geometry.Width != width || _geometry.Height != height)
        {
            var replacement = new GroupBitmap(width, height);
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
            _black ??= new GroupBitmap(width, height);
            _white ??= new GroupBitmap(width, height);
            _black.Pixels.Clear();
            _white.Pixels.Fill(0xFFFFFF);
            drawContent(_black.Dc, false);
            drawContent(_white.Dc, false);
            if (shadowOpacity != 0)
            {
                _glyphs ??= new GroupBitmap(width, height);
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
        int headerAlpha = GroupAppearanceSettings.GetTitleBarAlpha(transparency);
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
            int fillAlpha = y < headerHeight ? headerAlpha : backgroundAlpha;
            for (int x = outer.Left; x < outer.Right; x++)
            {
                int shadowAlpha = shadow.IsEmpty ? 0 : (shadow[x] * shadowOpacity + 127) / 255;
                row[x] = PixelCompositing.Composite(row[x], black[x], white[x],
                    x >= inner.Left && x < inner.Right ? fillAlpha : 255, shadowAlpha, light);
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
}
