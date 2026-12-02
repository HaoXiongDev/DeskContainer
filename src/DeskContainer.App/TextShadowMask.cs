using DeskContainer.Core;

namespace DeskContainer.App;

internal static class TextShadowMask
{
    internal static byte[] CreateFalloff(uint dpi)
    {
        double radius = GroupAppearanceSettings.TextShadowRadiusDip * dpi / 96d;
        int extent = (int)Math.Ceiling(radius);
        var falloff = new byte[extent + 1];
        for (int distance = 0; distance <= extent; distance++)
        {
            double remaining = Math.Max(0, 1 - distance / radius);
            falloff[distance] = (byte)Math.Round(255 * remaining * remaining * (3 - 2 * remaining));
        }
        return falloff;
    }

    internal static void Build(ReadOnlySpan<uint> glyphs, Span<byte> horizontal, Span<byte> shadow,
        int width, int height, ReadOnlySpan<byte> falloff)
    {
        horizontal.Clear();
        shadow.Clear();
        int radius = falloff.Length - 1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int coverage = (int)(glyphs[row + x] & 255);
                if (coverage == 0) continue;
                for (int delta = Math.Max(-radius, -x); delta <= Math.Min(radius, width - 1 - x); delta++)
                {
                    int index = row + x + delta;
                    horizontal[index] = Math.Max(horizontal[index], Weighted(coverage, falloff[Math.Abs(delta)]));
                }
            }
        }
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int coverage = horizontal[row + x];
                if (coverage == 0) continue;
                for (int delta = Math.Max(-radius, -y); delta <= Math.Min(radius, height - 1 - y); delta++)
                {
                    int index = row + delta * width + x;
                    shadow[index] = Math.Max(shadow[index], Weighted(coverage, falloff[Math.Abs(delta)]));
                }
            }
        }
    }

    private static byte Weighted(int coverage, byte strength) => (byte)((coverage * strength + 127) / 255);
}
