using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal enum GroupDropCue { None, Add, Merge }

internal readonly record struct GroupContact(GlowSide Side, int Position)
{
    public static GroupContact AtPointer(Win32.Rect bounds, Win32.Point point, GlowSide? entrySide)
    {
        float x = (point.X - bounds.Left) / (float)Math.Max(1, bounds.Width) - 0.5f;
        float y = (point.Y - bounds.Top) / (float)Math.Max(1, bounds.Height) - 0.5f;
        var side = entrySide ?? Facing(x, y);
        return new(side, side is GlowSide.Left or GlowSide.Right ? point.Y : point.X);
    }

    public static GroupContact Between(Win32.Rect receiver, Win32.Rect source)
    {
        float x = (source.Left + source.Width / 2f - receiver.Left) / Math.Max(1, receiver.Width) - 0.5f;
        float y = (source.Top + source.Height / 2f - receiver.Top) / Math.Max(1, receiver.Height) - 0.5f;
        var side = Facing(x, y);
        return side is GlowSide.Left or GlowSide.Right
            ? new(side, Midpoint(Math.Max(receiver.Top, source.Top), Math.Min(receiver.Bottom, source.Bottom)))
            : new(side, Midpoint(Math.Max(receiver.Left, source.Left), Math.Min(receiver.Right, source.Right)));
    }

    private static GlowSide Facing(float x, float y) => Math.Abs(x) >= Math.Abs(y)
        ? x < 0 ? GlowSide.Left : GlowSide.Right
        : y < 0 ? GlowSide.Top : GlowSide.Bottom;

    private static int Midpoint(int start, int end) => start + (end - start) / 2;
}
