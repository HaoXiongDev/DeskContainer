namespace DeskContainer.Windows;

/// <summary>
/// A request to place one desktop item. Coordinates are Shell view coordinates, the same space
/// returned by <see cref="DesktopItem.X"/> / <see cref="DesktopItem.Y"/>.
/// </summary>
public sealed class DesktopMoveRequest
{
    public DesktopMoveRequest(string parsingName, int x, int y)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingName);
        ParsingName = parsingName;
        X = x;
        Y = y;
    }

    public string ParsingName { get; }

    public int X { get; }

    public int Y { get; }
}
