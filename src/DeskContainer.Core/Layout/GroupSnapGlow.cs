namespace DeskContainer.Core;

public enum GlowSide { Left, Right, Top, Bottom }

public readonly record struct SnapGlow(int NeighborIndex, EdgeGlow Edge);

// Start and End locate the overlap along an edge; both windows paint their full side.
public readonly record struct EdgeGlow(GlowSide Side, int Start, int End, int Intensity,
    bool Snapped = false, Guid Partner = default)
{
    public EdgeGlow Opposite => this with
    {
        Side = Side switch
        {
            GlowSide.Left => GlowSide.Right,
            GlowSide.Right => GlowSide.Left,
            GlowSide.Top => GlowSide.Bottom,
            _ => GlowSide.Top,
        },
    };
}
