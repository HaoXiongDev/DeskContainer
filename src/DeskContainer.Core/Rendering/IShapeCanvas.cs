namespace DeskContainer.Core;

public interface IShapeCanvas
{
    void Fill(LayoutRect bounds, uint color, float radius = 0);
    void Outline(LayoutRect bounds, float radius, float thickness, uint color);
    void Circle(GridPoint center, int radius, uint color) =>
        Fill(new(center.X - radius, center.Y - radius, 2 * radius, 2 * radius), color, radius);
}
