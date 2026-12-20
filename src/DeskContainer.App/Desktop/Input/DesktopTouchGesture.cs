using DeskContainer.Core;

namespace DeskContainer.App;

internal sealed class DesktopTouchGesture
{
    private const int HoldMilliseconds = 550;
    private GridPoint _origin;
    private long _started;
    private uint _id;
    private bool _moved;

    internal enum ReleaseAction { None, Select, Context }

    internal void Begin(uint id, GridPoint origin, long time)
    {
        if (_id != 0) return;
        _id = id;
        _origin = origin;
        _started = time;
        _moved = false;
    }

    internal void Move(uint id, GridPoint point, uint dpi)
    {
        if (id != _id) return;
        int slop = LayoutScale.ToPixels(12, dpi);
        _moved |= Math.Abs(point.X - _origin.X) > slop || Math.Abs(point.Y - _origin.Y) > slop;
    }

    internal ReleaseAction End(uint id, GridPoint point, uint dpi, long time)
    {
        if (_id == 0 || id != _id) return ReleaseAction.None;
        Move(id, point, dpi);
        Cancel(id);
        if (_moved) return ReleaseAction.None;
        return time - _started >= HoldMilliseconds ? ReleaseAction.Context : ReleaseAction.Select;
    }

    internal void Cancel(uint id)
    {
        if (id == _id) _id = 0;
    }
}
