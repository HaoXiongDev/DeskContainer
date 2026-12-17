using static System.Math;

namespace DeskContainer.Windows;

// A batch belongs to the Shell STA. Only the finished premultiplied pixels travel to the UI.
public sealed class IconRelief
{
    internal const double PaddingRatio = 40.0 / 256;
    private readonly int _side, _pad, _count;
    private readonly double _strength, _scale;
    private readonly byte[] _source;
    private readonly double[][] _planes;
    private readonly double[] _scratch;

    public int SourceSize { get; }

    public IconRelief(int iconPixels, double strength)
    {
        SourceSize = iconPixels > 96 ? 256 : 128;
        _strength = Clamp(strength, 0, 1);
        _scale = SourceSize / 256.0;
        _pad = (int)(SourceSize * PaddingRatio);
        _side = SourceSize + 2 * _pad;
        _count = _side * _side;
        _source = new byte[SourceSize * SourceSize * 4];
        _planes = new double[14][];
        for (int i = 0; i < _planes.Length; i++) _planes[i] = new double[_count];
        _scratch = new double[_count];
    }

    public unsafe void Prepare(DesktopItemVisual icon)
    {
        fixed (byte* buffer = _source)
        {
            WicIcons.WriteStraightAlpha(WicIcons.GetThreadFactory(), icon.Icon, (uint)SourceSize, (uint)SourceSize,
                (uint)(SourceSize * 4), (uint)_source.Length, (nint)buffer);
        }
        icon.ReliefPixels = Render(_source);
    }

    private int Scale(int value) => (int)Round(value * _scale, MidpointRounding.AwayFromZero);

    private static double Sat(double x) => Clamp(x, 0, 1);
    private static double Smooth(double x) { x = Sat(x); return x * x * (3 - 2 * x); }
    private double[] Blur(double[] input, int radius, int slot)
    {
        int r = Scale(radius);
        var a = _planes[slot];
        if (a != input) input.CopyTo(a, 0);
        var b = _scratch;
        // Three box-blur pairs. Transposing each pass keeps the next scan contiguous.
        for (int pass = 0; pass < 6; pass++)
        {
            for (int y = 0; y < _side; y++)
            {
                double sum = 0;
                for (int x = -r; x < _side; x++)
                {
                    if (x + r < _side) sum += a[y * _side + x + r];
                    if (x - r - 1 >= 0) sum -= a[y * _side + x - r - 1];
                    if (x >= 0) b[x * _side + y] = sum / (2 * r + 1);
                }
            }
            (a, b) = (b, a);
        }
        return a;
    }

    // Approximate the inward distance and bend a rounded bevel around each contour.
    private double[] Profile(double[] mask, double radius, double height, int soften, int slot)
    {
        var d = _planes[slot];
        for (int i = 0; i < _count; i++) d[i] = mask[i] < 0.5 ? 0 : 1000;
        radius *= _scale;
        height *= _scale;
        for (int step = 1; step >= -1; step -= 2)
            for (int i = step > 0 ? _side + 1 : _count - _side - 2; i >= _side + 1 && i < _count - _side - 1; i += step)
            {
                if (d[i] == 0) continue;
                int q = i - step * _side;
                d[i] = Min(d[i], Min(1 + Min(d[i - step], d[q]), 1.4142 + Min(d[q - 1], d[q + 1])));
            }
        for (int i = 0; i < _count; i++)
        {
            double u = Sat(d[i] / radius);
            d[i] = height * Sqrt(u * (2 - u));
        }
        return Blur(d, soften, slot);
    }

    internal byte[] Render(byte[] source)
    {
        var alpha = _planes[0];
        var face = _planes[1];
        var plate = _planes[2];
        var fold = _planes[3];
        Array.Clear(fold);
        for (int y = 0; y < SourceSize; y++)
            for (int x = 0; x < SourceSize; x++)
            {
                int i = (y + _pad) * _side + x + _pad;
                int offset = (y * SourceSize + x) * 4;
                var c = (B: source[offset], G: source[offset + 1], R: source[offset + 2], A: source[offset + 3]);
                double a = c.A / 255.0;
                alpha[i] = a;
                face[i] = a * Smooth((Min(c.R, Min(c.G, c.B)) - 175) / 65.0);
                plate[i] = a * Smooth((50 - Max(c.R, Max(c.G, c.B))) / 40.0);
                if (c.B > c.R + 90 && c.B > c.G + 45) fold[i] = a * Smooth((c.R - 5) / 24.0);
                if (c.R > 220 && c.G > 155 && c.B < 200) fold[i] = a * Smooth((c.B - 36) / 40.0);
            }
        var shape = Profile(alpha, 19, 14, 2, 4);
        var emblem = Profile(face, 5, 3.5, 1, 5);
        // Include anti-aliased neutral text in the dark plaque before calculating its bevel.
        var panelMask = _planes[6];
        plate.CopyTo(panelMask, 0);
        var localBlack = Blur(plate, 9, 7);
        for (int i = 0; i < _count; i++)
        {
            if (localBlack[i] <= .08 || alpha[i] == 0) continue;
            int k = SourceOffset(i);
            int b = source[k], g = source[k + 1], r = source[k + 2];
            if (Max(r, Max(g, b)) - Min(r, Min(g, b)) < 12)
                panelMask[i] = alpha[i];
        }
        var panel = Profile(panelMask, 6, 4, 1, 8);
        var step = Profile(fold, 5, 4, 1, 9);
        var cast = Blur(alpha, 9, 10);
        var contact = Blur(alpha, 3, 11);
        var logoShadow = Blur(face, 4, 12);
        var panelShadow = Blur(plate, 4, 13);
        // The local contrast mask in plane 7 is no longer needed.
        var foldShadow = Blur(fold, 3, 7);
        // The plate mask is no longer needed. Reuse it for local color-edge confidence.
        var edges = FoldEdges(source, plate);
        return Shade(source, alpha, face, fold, shape, emblem, panelMask, panel, step, cast, contact, logoShadow, panelShadow, foldShadow, edges);
    }

    // A hue threshold can cross a continuous gradient. Only light a fold where
    // neighboring opaque source pixels also show a distinct change in color.
    private double[] FoldEdges(byte[] source, double[] edges)
    {
        Array.Clear(edges);
        for (int y = 0; y < SourceSize; y++)
        {
            for (int x = 0; x < SourceSize; x++)
            {
                int k = (y * SourceSize + x) * 4;
                if (source[k + 3] < 192) continue;
                int i = (y + _pad) * _side + x + _pad;
                if (x > 0) Compare(k, i, 1);
                if (y > 0) Compare(k, i, _side);
            }
        }
        return Blur(edges, 2, 2);

        void Compare(int k, int i, int stride)
        {
            int previous = k - 4 * (stride == 1 ? 1 : SourceSize);
            if (source[previous + 3] < 192) return;
            int contrast = 0;
            for (int c = 0; c < 3; c++)
                contrast = Max(contrast, Abs(source[k + c] - source[previous + c]));
            if (contrast <= 12) return;
            double weight = 5 * Smooth((contrast - 12) / 32.0);
            edges[i] = Max(edges[i], weight);
            edges[i - stride] = Max(edges[i - stride], weight);
        }
    }

    private int SourceOffset(int i) => ((i / _side - _pad) * SourceSize + (i % _side - _pad)) * 4;

    private byte[] Shade(byte[] source, double[] alpha, double[] face, double[] fold, double[] shape,
        double[] emblem, double[] panelMask, double[] panel, double[] step, double[] cast, double[] contact,
        double[] logoShadow, double[] panelShadow, double[] foldShadow, double[] edges)
    {
        var pixels = new byte[_count * 4];
        int depth = (int)Round(8 * _strength * _scale);
        int farOffset = (depth + Scale(13)) * _side + Scale(3);
        int nearOffset = (depth + Scale(3)) * _side;
        int logoOffset = Scale(5) * _side + 1;
        int panelOffset = Scale(6) * _side;
        int foldOffset = Scale(4) * _side;
        for (int y = 1; y < _side - 1; y++)
            for (int x = 1; x < _side - 1; x++)
            {
                int i = y * _side + x;
                double u = (x - _pad) / (double)SourceSize, v = (y - _pad) / (double)SourceSize;
                double a = alpha[i];
                double shadow = 0;
                if (i >= farOffset)
                    shadow = _strength * (.38 * cast[i - farOffset] + .39 * contact[i - nearOffset]);
                double side = 0;
                int edge = i;
                for (int j = 1; j <= depth && j <= y; j++)
                {
                    int k = i - _side * j;
                    if (alpha[k] > side) { side = alpha[k]; edge = k; }
                }
                double layer = (1 - a) * side;
                double opacity = a + layer + (1 - a - layer) * shadow;
                if (opacity < .003) continue;
                double foldWeight = Sat(edges[i]);
                double Slope(int delta)
                {
                    double D(double[] h) => .5 * (h[i + delta] - h[i - delta]);
                    return D(shape) + D(emblem) * (1 - .55 * panelMask[i]) + D(panel) + D(step) * foldWeight;
                }
                double nx = -Slope(1) + (u - .5) * .48;
                double ny = -Slope(_side) + (v - .5) * .48;
                double normal = Sqrt(nx * nx + ny * ny + 1);
                double diffuse = (-.40 * nx - .66 * ny + .63) / normal;
                double spec = Pow(Sat((-.236 * nx - .407 * ny + .882) / normal), 22);
                double rim = Pow(Sat((.34 * nx + .77 * ny + .54) / normal), 9);
                double occlusion = i < panelOffset ? 0 :
                    .48 * logoShadow[i - logoOffset] * (1 - face[i]) +
                    .35 * panelShadow[i - panelOffset] * (1 - panelMask[i]) +
                    .35 * foldShadow[i - foldOffset] * (1 - fold[i]) * foldWeight;
                double sheen = Exp(-Pow((v + .36 * u - .18) / .30, 2));
                double shade = 1 + _strength * (.31 * (diffuse - .63) - .045 * v - occlusion);
                double gloss = (1 - .50 * panelMask[i]) * _strength * (.41 * spec + .21 * rim + .105 * sheen + .09 * Sat(1 - 1 / normal));
                int front = a > 0 ? SourceOffset(i) : 0;
                int wallOffset = side > 0 ? SourceOffset(edge) : 0;
                byte Channel(int value, int edgeValue)
                {
                    double lit = Clamp(value * shade, 0, 255);
                    lit += (255 - lit) * gloss;
                    double wall = edgeValue * (.59 + .13 * (1 - u));
                    return (byte)Clamp(Round(lit * a + wall * layer), 0, 255);
                }
                pixels[4 * i] = Channel(source[front], source[wallOffset]);
                pixels[4 * i + 1] = Channel(source[front + 1], source[wallOffset + 1]);
                pixels[4 * i + 2] = Channel(source[front + 2], source[wallOffset + 2]);
                pixels[4 * i + 3] = (byte)Round(255 * opacity);
            }
        return pixels;
    }
}
