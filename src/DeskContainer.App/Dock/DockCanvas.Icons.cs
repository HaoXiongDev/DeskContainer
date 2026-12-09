using DeskContainer.Core;
using System.Runtime.CompilerServices;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockCanvas
{
    private static readonly ConditionalWeakTable<DesktopItemVisual, IconPixels> Icons = new();

    public void Icon(DesktopItemVisual? icon, Win32.Rect rect)
    {
        if (icon is null || icon.IsInvalid) return;
        int size = Math.Min(rect.Width, rect.Height);
        if (size <= 0) return;
        var frame = _frame!;
        ReadOnlySpan<uint> source = Icons.GetValue(icon, static visual => new IconPixels(visual)).AtSize(size);
        var pixels = frame.Pixels;
        int left = Math.Max(rect.Left, 0);
        int right = Math.Min(rect.Left + size, frame.Width);
        int top = Math.Max(rect.Top, 0);
        int bottom = Math.Min(rect.Top + size, frame.Height);
        for (int y = top; y < bottom; y++)
        {
            var row = pixels.Slice(y * frame.Width, frame.Width);
            var iconRow = source.Slice((y - rect.Top) * size, size);
            for (int x = left; x < right; x++) row[x] = Over(iconRow[x - rect.Left], row[x]);
        }
    }

    private sealed class IconPixels
    {
        private const int OriginalSize = 256;
        private readonly uint[] _original;
        private uint[] _scaled = [];
        private int _scaledSize;

        public IconPixels(DesktopItemVisual icon)
        {
            using var black = new DockBitmap(OriginalSize, OriginalSize);
            using var white = new DockBitmap(OriginalSize, OriginalSize);
            black.Pixels.Fill(0xff000000);
            white.Pixels.Fill(0xffffffff);
            Win32.DrawIconEx(black.Dc, 0, 0, icon.Icon, OriginalSize, OriginalSize, 0, 0, 3);
            Win32.DrawIconEx(white.Dc, 0, 0, icon.Icon, OriginalSize, OriginalSize, 0, 0, 3);
            Win32.GdiFlush();

            var dark = black.Pixels;
            var light = white.Pixels;
            _original = new uint[dark.Length];
            for (int i = 0; i < _original.Length; i++)
                _original[i] = PixelCompositing.Composite(0, dark[i], light[i], 0);
        }

        public ReadOnlySpan<uint> AtSize(int size)
        {
            if (size == OriginalSize) return _original;
            if (_scaledSize == size) return _scaled.AsSpan(0, size * size);
            if (_scaled.Length < size * size) _scaled = new uint[size * size * 2];
            if (size < OriginalSize) Downsample(size);
            else Upscale(size);
            _scaledSize = size;
            return _scaled.AsSpan(0, size * size);
        }

        private void Downsample(int size)
        {
            // Integrate the exact source footprint in premultiplied color. Blending with a
            // coarser intermediate makes small strokes noticeably softer at non-power-of-two sizes.
            const int area = OriginalSize * OriginalSize;
            Span<Footprint> footprints = stackalloc Footprint[size];
            for (int i = 0; i < size; i++) footprints[i] = new(i * OriginalSize, (i + 1) * OriginalSize, size);
            for (int y = 0; y < size; y++)
            {
                var rows = footprints[y];
                for (int x = 0; x < size; x++)
                {
                    var columns = footprints[x];
                    int alpha = 0, red = 0, green = 0, blue = 0;
                    for (int sy = rows.First; sy <= rows.Last; sy++)
                    {
                        int vertical = rows.Weight(sy, size);
                        for (int sx = columns.First; sx <= columns.Last; sx++)
                        {
                            uint pixel = _original[sy * OriginalSize + sx];
                            int weight = columns.Weight(sx, size) * vertical;
                            alpha += (int)(pixel >> 24) * weight;
                            red += (int)(pixel >> 16 & 255) * weight;
                            green += (int)(pixel >> 8 & 255) * weight;
                            blue += (int)(pixel & 255) * weight;
                        }
                    }
                    _scaled[y * size + x] = (uint)((alpha + area / 2) / area << 24 |
                        (red + area / 2) / area << 16 | (green + area / 2) / area << 8 | (blue + area / 2) / area);
                }
            }
        }

        private readonly struct Footprint(int start, int end, int size)
        {
            public int First { get; } = start / size;
            public int Last { get; } = (end - 1) / size;

            public int Weight(int index, int targetSize) =>
                Math.Min(end, (index + 1) * targetSize) - Math.Max(start, index * targetSize);
        }

        private void Upscale(int size)
        {
            for (int y = 0; y < size; y++)
            {
                double v = Math.Clamp((y + 0.5) * OriginalSize / size - 0.5, 0, OriginalSize - 1);
                int y0 = (int)v, y1 = Math.Min(y0 + 1, OriginalSize - 1);
                int weightY = (int)Math.Round((v - y0) * 255);
                for (int x = 0; x < size; x++)
                {
                    double u = Math.Clamp((x + 0.5) * OriginalSize / size - 0.5, 0, OriginalSize - 1);
                    int x0 = (int)u, x1 = Math.Min(x0 + 1, OriginalSize - 1);
                    int weightX = (int)Math.Round((u - x0) * 255);
                    uint top = Interpolate(_original[y0 * OriginalSize + x0], _original[y0 * OriginalSize + x1], weightX);
                    uint bottom = Interpolate(_original[y1 * OriginalSize + x0], _original[y1 * OriginalSize + x1], weightX);
                    _scaled[y * size + x] = Interpolate(top, bottom, weightY);
                }
            }
        }

        private static uint Interpolate(uint first, uint second, int weight) =>
            PixelCompositing.BlendCoverage(first, 255 - weight, second, weight);
    }
}
