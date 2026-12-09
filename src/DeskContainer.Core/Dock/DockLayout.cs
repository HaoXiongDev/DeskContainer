namespace DeskContainer.Core;

public readonly record struct DockTileTarget(double Center, double Size);

public readonly record struct DockLayout(LayoutRect Bounds, int IconSize, int Slot, int Gap, int Padding, uint Dpi)
{
    public static DockLayout Measure(LayoutRect workArea, int anchor, int count, bool expanded, uint dpi)
    {
        int width = Math.Max(1, Math.Min(workArea.Width, Math.Max(Scale(300), count * Scale(58) + Scale(244))));
        int height = Math.Max(1, Math.Min(Scale(expanded ? 350 : 145), anchor - workArea.Top));
        int gap = Scale(8);
        int iconSize = Math.Min(Scale(48), Math.Max(1,
            (width - Math.Min(width / 3, Scale(120))) / Math.Max(1, count) - gap));
        return new(new(workArea.Left + (workArea.Width - width) / 2, anchor - height, width, height),
            iconSize, iconSize + gap, gap, Scale(14), dpi);

        int Scale(int dip) => LayoutScale.ToPixels(dip, dpi);
    }

    public double Arrange(Span<DockTileTarget> tiles, double hoverX, bool magnify)
    {
        double center = Bounds.Width / 2d;
        double baseLeft = center - (tiles.Length - 1) * Slot / 2d;
        double room = Math.Max(0, Bounds.Width - tiles.Length * Slot - 2 * Padding);
        double maximum = Math.Min(IconSize * 0.58, room / 3);
        double rowWidth = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            double distance = Math.Abs(baseLeft + i * Slot - hoverX);
            double weight = magnify && distance < Slot * 2.05
                ? (1 + Math.Cos(Math.PI * distance / (Slot * 2.05))) / 2
                : 0;
            double size = Math.Max(1, IconSize + maximum * weight);
            tiles[i] = new(0, size);
            rowWidth += size + Gap;
        }
        rowWidth = Math.Max(0, rowWidth - Gap);

        double position = center - rowWidth / 2;
        for (int i = 0; i < tiles.Length; i++)
        {
            double size = tiles[i].Size;
            tiles[i] = new(position + size / 2, size);
            position += size + Gap;
        }
        return Math.Min(Bounds.Width, Math.Max(LayoutScale.ToPixels(170, Dpi), rowWidth + Padding * 2));
    }

    public static int InsertionIndex(double localCenter, int width, int slot, int count)
    {
        // Stable slots keep a neighbor's animation from reversing the insertion.
        double firstCenter = (width - (count - 1) * slot) / 2d;
        return Math.Clamp((int)Math.Round((localCenter - firstCenter) / slot), 0, count - 1);
    }
}

public readonly record struct DockFolderLayout(double X, double Y, int DockWidth, int Width, int Height, int Stride, uint Dpi)
{
    public static DockFolderLayout Measure(double x, LayoutRect anchor, int dockWidth, int count, uint dpi)
    {
        double y = anchor.Top + anchor.Height * 0.45;
        return new(x, y, dockWidth, Math.Max(1, Math.Min(Scale(198), dockWidth - Scale(24))), Scale(34),
            Math.Min(Scale(39), Math.Max(1, ((int)y - Scale(64)) / Math.Max(1, count - 1))), dpi);

        int Scale(int dip) => LayoutScale.ToPixels(dip, dpi);
    }

    public LayoutRect CardBounds(int index, double progress)
    {
        double direction = X >= DockWidth / 2d ? -1 : 1;
        double curve = LayoutScale.ToPixels(4 * index + 0.72 * index * index, Dpi) * direction;
        double center = X + curve * progress;
        int collapsedWidth = LayoutScale.ToPixels(50, Dpi), collapsedHeight = LayoutScale.ToPixels(14, Dpi);
        int width = Math.Max(1, (int)Math.Round(collapsedWidth + (Width - collapsedWidth) * progress));
        int height = Math.Max(1, (int)Math.Round(collapsedHeight + (Height - collapsedHeight) * progress));
        int left = Math.Clamp((int)Math.Round(center - width / 2d), 0, Math.Max(0, DockWidth - width));
        int top = (int)Math.Round(Y - (LayoutScale.ToPixels(55, Dpi) + index * Stride) * progress - height / 2d);
        return new(left, top, width, height);
    }
}
