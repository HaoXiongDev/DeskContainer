using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;

namespace DeskContainer.Windows;

public sealed partial class CompositionInk
{
    public void FillCircle(Vector2 center, float radius, uint argb) =>
        _drawing.FillCircle(center, radius, ColorOf(argb));

    public void StrokeCircle(Vector2 center, float radius, float thickness, uint argb) =>
        _drawing.DrawCircle(center, radius, ColorOf(argb), thickness);

    public void FillRadialGradient(Win32.Rect bounds, Vector2 center, float radius, uint color)
    {
        using var brush = new CanvasRadialGradientBrush(DesktopRendering.Context.Device, ColorOf(color), ColorOf(color & 0xFFFFFF))
        {
            Center = center,
            RadiusX = radius,
            RadiusY = radius,
        };
        _drawing.FillRectangle(new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height), brush);
    }

    public void FillLinearGradient(Win32.Rect bounds, float radius, uint startArgb, uint endArgb)
    {
        using var brush = new CanvasLinearGradientBrush(DesktopRendering.Context.Device, ColorOf(startArgb), ColorOf(endArgb))
        {
            StartPoint = new Vector2(bounds.Left, bounds.Top),
            EndPoint = new Vector2(bounds.Right, bounds.Bottom),
        };
        _drawing.FillRoundedRectangle(new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height), radius, radius, brush);
    }

    public void FillPolygon(ReadOnlySpan<Vector2> points, uint argb)
    {
        if (points.Length < 3)
        {
            return;
        }

        using var builder = new CanvasPathBuilder(DesktopRendering.Context.Device);
        builder.BeginFigure(points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            builder.AddLine(points[i]);
        }

        builder.EndFigure(CanvasFigureLoop.Closed);
        using var geometry = CanvasGeometry.CreatePath(builder);
        _drawing.FillGeometry(geometry, ColorOf(argb));
    }

    public void DrawBgraBitmap(byte[] bgraPixels, int pixelWidth, int pixelHeight, Win32.Rect destination, float radius = 0)
    {
        if (bgraPixels.Length < pixelWidth * pixelHeight * 4 || pixelWidth <= 0 || pixelHeight <= 0 ||
            destination.Width <= 0 || destination.Height <= 0)
        {
            return;
        }

        using var bitmap = CreateBitmap(bgraPixels, pixelWidth, pixelHeight, CanvasAlphaMode.Premultiplied);
        if (radius > 0.5f)
        {
            using var clipGeom = CanvasGeometry.CreateRoundedRectangle(
                DesktopRendering.Context.Device,
                new Rect(destination.Left, destination.Top, destination.Width, destination.Height),
                radius,
                radius);
            using var layer = _drawing.CreateLayer(1f, clipGeom);
            DrawBitmap(bitmap, destination);
        }
        else
        {
            DrawBitmap(bitmap, destination);
        }
    }

    public void DrawTextAligned(
        string text,
        Win32.Rect bounds,
        float size,
        int weight,
        uint argb,
        bool rightAligned = false,
        bool middle = true,
        bool wrap = false,
        string family = "Segoe UI Variable")
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || string.IsNullOrEmpty(text))
        {
            return;
        }

        using var format = new CanvasTextFormat
        {
            FontFamily = family,
            FontSize = size,
            FontWeight = new() { Weight = (ushort)weight },
            HorizontalAlignment = rightAligned ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left,
            WordWrapping = wrap ? CanvasWordWrapping.Wrap : CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
            TrimmingSign = CanvasTrimmingSign.Ellipsis,
        };
        using var layout = new CanvasTextLayout(
            DesktopRendering.Context.Device,
            text,
            format,
            Math.Max(1, bounds.Width),
            Math.Max(1, bounds.Height));
        float y = bounds.Top + (middle ? (float)Math.Max(0, (bounds.Height - layout.LayoutBounds.Height) / 2) : 0);
        using var clip = _drawing.CreateLayer(1f, new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        _drawing.DrawTextLayout(layout, bounds.Left, y, ColorOf(argb));
    }
}
