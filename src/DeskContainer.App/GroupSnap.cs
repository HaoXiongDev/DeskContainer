using DeskContainer.Windows;

namespace DeskContainer.App;

// All rectangles are in physical screen pixels. Convert the distances at the destination monitor.
internal sealed class GroupSnap(IReadOnlyList<Win32.Rect> neighbors, IReadOnlyList<DesktopMonitor> monitors, GroupSnapSettings settings)
{
    private DesktopMonitor? _monitor;
    private int? _snappedX;
    private int? _snappedY;

    public Win32.Rect Apply(Win32.Rect bounds)
    {
        if (!settings.Enabled) return bounds;

        int centerX = bounds.Left + bounds.Width / 2;
        int centerY = bounds.Top + bounds.Height / 2;
        var monitor = monitors.FirstOrDefault(m => Contains(m.WorkArea, centerX, centerY));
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
        var horizontal = FindCandidate(bounds, workArea, horizontal: true, gap, distance, release, _snappedX);
        var vertical = FindCandidate(bounds, workArea, horizontal: false, gap, distance, release, _snappedY);

        // A correction on one axis can remove the overlap needed on the other axis.
        if (horizontal is { } x && vertical is { } y)
        {
            if (!x.IsNear(y.Position, y.Position + bounds.Height, gap, release)) horizontal = null;
            else if (!y.IsNear(x.Position, x.Position + bounds.Width, gap, release)) vertical = null;
        }

        _snappedX = horizontal?.Position;
        _snappedY = vertical?.Position;
        return new(_snappedX ?? bounds.Left, _snappedY ?? bounds.Top, bounds.Width, bounds.Height);
    }

    private Candidate? FindCandidate(Win32.Rect bounds, Win32.Rect workArea, bool horizontal,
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
        if (otherStart < otherWorkStart || otherEnd > otherWorkEnd) return null;

        Candidate? best = null;
        int bestDistance = int.MaxValue;
        foreach (var neighbor in neighbors)
        {
            if (!Contains(workArea, neighbor.Left + neighbor.Width / 2, neighbor.Top + neighbor.Height / 2))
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

    private static bool Contains(Win32.Rect bounds, int x, int y) =>
        x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;

    private static int Scale(int value, uint dpi) => (int)Math.Round(value * dpi / 96d);

    private readonly record struct Candidate(int Position, int NeighborStart, int NeighborEnd, bool Adjacent)
    {
        public bool IsNear(int start, int end, int gap, int tolerance)
        {
            int separation = Math.Max(NeighborStart - end, start - NeighborEnd);
            // For adjacency the facing edges must overlap. Alignment is offered only near a neighboring side.
            return Adjacent ? separation < 0 : separation >= -tolerance && separation <= gap + tolerance;
        }
    }
}
