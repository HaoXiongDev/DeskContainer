namespace DeskContainer.Core;

// All rectangles are in physical screen pixels. Convert the distances at the destination monitor.
public sealed class GroupSnap(IReadOnlyList<LayoutRect> neighbors, IReadOnlyList<LayoutMonitor> monitors, GroupSnapSettings settings)
{
    private LayoutMonitor? _monitor;
    private const int WorkAreaIndex = -1;
    private Candidate? _snappedX;
    private Candidate? _snappedY;
    private ResizeAlignment? _resizeX;
    private ResizeAlignment? _resizeY;
    private bool _resizing;

    public bool GlowEnabled => settings.Enabled && settings.GlowEnabled;

    public (SnapGlow? Horizontal, SnapGlow? Vertical) GetGlow(LayoutRect bounds)
    {
        if (!GlowEnabled || _monitor is not { } monitor) return default;

        int gap = Scale(settings.GapDip, monitor.Dpi);
        int distance = Scale(settings.SnapDistanceDip, monitor.Dpi);
        int release = Scale(settings.ReleaseDistanceDip, monitor.Dpi);
        int bestHorizontal = int.MaxValue, bestVertical = int.MaxValue;
        SnapGlow? horizontal = null, vertical = null;
        for (int index = 0; index < neighbors.Count; index++)
        {
            var neighbor = neighbors[index];
            if (!monitor.WorkArea.Contains(neighbor.Center))
                continue;

            int top = Math.Max(bounds.Top, neighbor.Top), bottom = Math.Min(bounds.Bottom, neighbor.Bottom);
            int left = Math.Max(bounds.Left, neighbor.Left), right = Math.Min(bounds.Right, neighbor.Right);
            Consider(ref horizontal, index, GlowSide.Left, bounds.Left - neighbor.Right, top, bottom);
            Consider(ref horizontal, index, GlowSide.Right, neighbor.Left - bounds.Right, top, bottom);
            Consider(ref vertical, index, GlowSide.Top, bounds.Top - neighbor.Bottom, left, right);
            Consider(ref vertical, index, GlowSide.Bottom, neighbor.Top - bounds.Bottom, left, right);
        }
        var screenX = _resizing ? _resizeX?.Edge : _snappedX;
        var screenY = _resizing ? _resizeY?.Edge : _snappedY;
        if (screenX is { ScreenSide: { } x } sx)
            horizontal = ScreenGlow(x, bounds.Top, bounds.Bottom, sx.Position);
        if (screenY is { ScreenSide: { } y } sy)
            vertical = ScreenGlow(y, bounds.Left, bounds.Right, sy.Position);
        return (horizontal, vertical);

        SnapGlow ScreenGlow(GlowSide side, int start, int end, int target)
        {
            int current = _resizing ? PositionOf(bounds, side)
                : side is GlowSide.Left or GlowSide.Right ? bounds.Left : bounds.Top;
            int deviation = Math.Abs(current - target);
            int intensity = 100 - 16 * Math.Min(deviation, release) / Math.Max(1, release);
            return new(WorkAreaIndex, new(side, start, end, intensity, Snapped: deviation == 0));
        }

        void Consider(ref SnapGlow? best, int index, GlowSide side, int separation, int start, int end)
        {
            int deviation = Math.Abs(separation - gap);
            if (start >= end) return;
            bool acrossHorizontalGap = side is GlowSide.Left or GlowSide.Right;
            var resized = acrossHorizontalGap ? _resizeX : _resizeY;
            var aligned = acrossHorizontalGap ? _resizeY : _resizeX;
            bool resizeAligned = aligned is { Edge.Adjacent: false } alignment && alignment.NeighborIndex == index;

            // Dragging follows the pointer until release, so compare the proposed snap position
            // with the lock even when the visible edge still overlaps its neighbor slightly.
            bool locked = _resizing
                ? resized is { Edge.Adjacent: true } facing && facing.NeighborIndex == index && facing.Side == side
                : side switch
            {
                GlowSide.Left => _snappedX?.Position == neighbors[index].Right + gap,
                GlowSide.Right => _snappedX?.Position == neighbors[index].Left - gap - bounds.Width,
                GlowSide.Top => _snappedY?.Position == neighbors[index].Bottom + gap,
                _ => _snappedY?.Position == neighbors[index].Top - gap - bounds.Height,
            };
            if (_resizing && !locked && !resizeAligned) return;
            int range = locked || resizeAligned ? release : distance;
            if (deviation > range) return;
            ref int nearest = ref (acrossHorizontalGap ? ref bestHorizontal : ref bestVertical);
            int priority = locked ? -2 : resizeAligned ? -1 : deviation;
            if (priority >= nearest) return;
            nearest = priority;
            int intensity = resizeAligned ? 100 : 100 - 16 * deviation / Math.Max(1, range);
            best = new SnapGlow(index, new EdgeGlow(side, start, end, intensity, resizeAligned || (locked && deviation == 0)));
        }
    }

    public LayoutRect Apply(LayoutRect bounds)
    {
        if (!settings.Enabled) return bounds;
        _resizing = false;
        _resizeX = _resizeY = null;

        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains(bounds.Center));
        if (_monitor != monitor)
        {
            _snappedX = null;
            _snappedY = null;
            _monitor = monitor;
        }

        if (monitor is null) return bounds;

        int gap = Scale(settings.GapDip, monitor.Dpi);
        int distance = Scale(settings.SnapDistanceDip, monitor.Dpi);
        int release = Scale(settings.ReleaseDistanceDip, monitor.Dpi);
        var workArea = monitor.WorkArea;
        var horizontal = FindCandidate(bounds, workArea, horizontal: true, gap, distance, release, _snappedX?.Position);
        var vertical = FindCandidate(bounds, workArea, horizontal: false, gap, distance, release, _snappedY?.Position);

        // A correction on one axis can remove the overlap needed on the other axis.
        if (horizontal is { } x && vertical is { } y)
        {
            if (!x.IsNear(y.Position, y.Position + bounds.Height, gap, release)) horizontal = null;
            else if (!y.IsNear(x.Position, x.Position + bounds.Width, gap, release)) vertical = null;
        }

        _snappedX = horizontal;
        _snappedY = vertical;
        return new(horizontal?.Position ?? bounds.Left, vertical?.Position ?? bounds.Top, bounds.Width, bounds.Height);
    }

    public LayoutRect ApplyResize(LayoutRect bounds, GlowSide? horizontalSide, GlowSide? verticalSide,
        int minimumWidth, int minimumHeight)
    {
        if (!settings.Enabled) return bounds;
        _resizing = true;

        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains(bounds.Center));
        if (_monitor != monitor)
        {
            _resizeX = null;
            _resizeY = null;
            _monitor = monitor;
        }

        if (monitor is null) return bounds;
        int gap = Scale(settings.GapDip, monitor.Dpi);
        int distance = Scale(settings.SnapDistanceDip, monitor.Dpi);
        int release = Scale(settings.ReleaseDistanceDip, monitor.Dpi);
        _resizeX = horizontalSide is { } horizontal
            ? FindResizeAlignment(bounds, monitor.WorkArea, horizontal, minimumWidth, gap, distance, release, _resizeX)
            : null;
        _resizeY = verticalSide is { } vertical
            ? FindResizeAlignment(bounds, monitor.WorkArea, vertical, minimumHeight, gap, distance, release, _resizeY)
            : null;

        if (_resizeX is { } x && _resizeY is { } y)
        {
            var projected = ResizeTo(ResizeTo(bounds, x), y);
            if (!x.Edge.IsNear(projected.Top, projected.Bottom, gap, x.Tolerance)) _resizeX = null;
            else if (!y.Edge.IsNear(projected.Left, projected.Right, gap, y.Tolerance)) _resizeY = null;
        }

        if (_resizeX is { } width) bounds = ResizeTo(bounds, width);
        if (_resizeY is { } height) bounds = ResizeTo(bounds, height);
        return bounds;
    }

    private ResizeAlignment? FindResizeAlignment(LayoutRect bounds, LayoutRect workArea, GlowSide side,
        int minimumSize, int gap, int distance, int release, ResizeAlignment? locked)
    {
        bool horizontal = side is GlowSide.Left or GlowSide.Right;
        bool leading = side is GlowSide.Left or GlowSide.Top;
        int position = PositionOf(bounds, side);
        int minimum = horizontal ? workArea.Left : workArea.Top;
        int maximum = horizontal ? workArea.Right : workArea.Bottom;
        if (leading) maximum = Math.Min(maximum, (horizontal ? bounds.Right : bounds.Bottom) - minimumSize);
        else minimum = Math.Max(minimum, (horizontal ? bounds.Left : bounds.Top) + minimumSize);
        int otherStart = horizontal ? bounds.Top : bounds.Left;
        int otherEnd = horizontal ? bounds.Bottom : bounds.Right;

        ResizeAlignment? best = null;
        int bestPriority = int.MaxValue;
        if (settings.ScreenEdgeEnabled)
        {
            int inset = settings.KeepScreenGap ? gap : 0;
            Consider(WorkAreaIndex, workArea, PositionOf(workArea, side) + (leading ? inset : -inset), adjacent: true);
        }
        for (int index = 0; index < neighbors.Count; index++)
        {
            var neighbor = neighbors[index];
            if (!workArea.Contains(neighbor.Center))
                continue;
            int facing = leading
                ? (horizontal ? neighbor.Right : neighbor.Bottom) + gap
                : (horizontal ? neighbor.Left : neighbor.Top) - gap;
            Consider(index, neighbor, facing, adjacent: true);
            Consider(index, neighbor, PositionOf(neighbor, side), adjacent: false);
        }
        return best;

        void Consider(int index, LayoutRect neighbor, int alignment, bool adjacent)
        {
            bool retained = locked is { } previous && previous.NeighborIndex == index &&
                previous.Side == side && previous.Edge.Adjacent == adjacent;
            int tolerance = retained ? release : distance;
            int offset = Math.Abs(alignment - position);
            if (alignment < minimum || alignment > maximum || offset > tolerance) return;
            // Keep the current lock, then prefer a facing gap over incidental same-side alignment.
            int priority = retained ? -1 : adjacent ? offset : distance + 1 + offset;
            if (priority >= bestPriority) return;
            var edge = new Candidate(alignment, horizontal ? neighbor.Top : neighbor.Left,
                horizontal ? neighbor.Bottom : neighbor.Right, adjacent, index == WorkAreaIndex ? side : null);
            if (!edge.IsNear(otherStart, otherEnd, gap, tolerance)) return;
            best = new ResizeAlignment(index, side, edge, tolerance);
            bestPriority = priority;
        }
    }

    private static int PositionOf(LayoutRect bounds, GlowSide side) => side switch
    {
        GlowSide.Left => bounds.Left,
        GlowSide.Right => bounds.Right,
        GlowSide.Top => bounds.Top,
        _ => bounds.Bottom,
    };

    private static LayoutRect ResizeTo(LayoutRect bounds, ResizeAlignment alignment) => alignment.Side switch
    {
        GlowSide.Left => bounds with { Left = alignment.Edge.Position },
        GlowSide.Right => bounds with { Right = alignment.Edge.Position },
        GlowSide.Top => bounds with { Top = alignment.Edge.Position },
        _ => bounds with { Bottom = alignment.Edge.Position },
    };

    private readonly record struct ResizeAlignment(int NeighborIndex, GlowSide Side, Candidate Edge, int Tolerance);

    private Candidate? FindCandidate(LayoutRect bounds, LayoutRect workArea, bool horizontal,
        int gap, int distance, int release, int? snappedPosition)
    {
        int start = horizontal ? bounds.Left : bounds.Top;
        int size = horizontal ? bounds.Width : bounds.Height;
        int otherStart = horizontal ? bounds.Top : bounds.Left;
        int otherEnd = horizontal ? bounds.Bottom : bounds.Right;
        int workStart = horizontal ? workArea.Left : workArea.Top;
        int workEnd = horizontal ? workArea.Right : workArea.Bottom;
        int otherWorkStart = horizontal ? workArea.Top : workArea.Left;
        int otherWorkEnd = horizontal ? workArea.Bottom : workArea.Right;
        Candidate? best = null;
        int bestDistance = int.MaxValue;
        // A corner can overshoot both edges before the axes are corrected together.
        if (settings.ScreenEdgeEnabled)
        {
            int inset = settings.KeepScreenGap ? gap : 0;
            Consider(new(workStart + inset, otherWorkStart, otherWorkEnd, true, horizontal ? GlowSide.Left : GlowSide.Top));
            Consider(new(workEnd - inset - size, otherWorkStart, otherWorkEnd, true, horizontal ? GlowSide.Right : GlowSide.Bottom));
        }
        if (otherStart < otherWorkStart || otherEnd > otherWorkEnd) return best;

        foreach (var neighbor in neighbors)
        {
            if (!workArea.Contains(neighbor.Center))
                continue;

            int near = horizontal ? neighbor.Left : neighbor.Top;
            int far = horizontal ? neighbor.Right : neighbor.Bottom;
            int otherNear = horizontal ? neighbor.Top : neighbor.Left;
            int otherFar = horizontal ? neighbor.Bottom : neighbor.Right;
            Consider(new(near - gap - size, otherNear, otherFar, Adjacent: true));
            Consider(new(far + gap, otherNear, otherFar, Adjacent: true));
            Consider(new(near, otherNear, otherFar, Adjacent: false));
            Consider(new(far - size, otherNear, otherFar, Adjacent: false));
        }
        return best;

        void Consider(Candidate candidate)
        {
            int offset = Math.Abs(candidate.Position - start);
            bool locked = candidate.Position == snappedPosition;
            int limit = locked ? release : distance;
            if (offset > limit || candidate.Position < workStart || candidate.Position + size > workEnd ||
                !candidate.IsNear(otherStart, otherEnd, gap, limit))
                return;

            int priority = locked ? -1 : offset;
            if (priority >= bestDistance) return;
            best = candidate;
            bestDistance = priority;
        }
    }

    private static int Scale(int value, uint dpi) => LayoutScale.ToPixels(value, dpi);

    private readonly record struct Candidate(int Position, int NeighborStart, int NeighborEnd, bool Adjacent,
        GlowSide? ScreenSide = null)
    {
        public bool IsNear(int start, int end, int gap, int tolerance)
        {
            int separation = Math.Max(NeighborStart - end, start - NeighborEnd);
            // For adjacency the facing edges must overlap. Alignment is offered only near a neighboring side.
            return Adjacent ? separation < 0 : separation >= -tolerance && separation <= gap + tolerance;
        }
    }
}
