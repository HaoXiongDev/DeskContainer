using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;

namespace DeskContainer.Windows;

public class CompositionCanvas : IDisposable
{
    private CanvasCommandList? _drawing;
    private CompositionDrawingSurface? _surface;
    private CompositionSurfaceBrush? _brush;
    private SpriteVisual? _visual;
    private ContainerVisual? _parent;
    private int _width, _height;

    public bool NeedsRedraw => _drawing is null;
    public SpriteVisual Visual => _visual ??= DesktopRendering.Context.Compositor.CreateSpriteVisual();

    public void Attach(ContainerVisual parent)
    {
        _parent = parent;
        parent.Children.InsertAtTop(Visual);
        if (_drawing is not null) Present();
    }

    public void Draw(int width, int height, Action<CompositionInk> paint)
    {
        var commands = new CanvasCommandList(DesktopRendering.Context.Device);
        try
        {
            using var drawing = commands.CreateDrawingSession();
            using var clip = drawing.CreateLayer(1, new Rect(0, 0, width, height));
            paint(new CompositionInk(drawing));
        }
        catch
        {
            commands.Dispose();
            throw;
        }

        _drawing?.Dispose();
        _drawing = commands;
        _width = width;
        _height = height;
        if (_parent is not null) Present();
    }

    private void Present()
    {
        if (_width <= 0 || _height <= 0) return;
        if (_surface is null)
        {
            _surface = DesktopRendering.Context.Graphics.CreateDrawingSurface(new Size(_width, _height),
                DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
            _brush = Visual.Compositor.CreateSurfaceBrush(_surface);
            // The drawing surface and the visual may acquire their new sizes on
            // different frames. Keep the bitmap at its original pixel scale.
            _brush.Stretch = CompositionStretch.None;
            _brush.HorizontalAlignmentRatio = 0;
            _brush.VerticalAlignmentRatio = 0;
            Visual.Brush = _brush;
        }
        else if (_surface.Size.Width != _width || _surface.Size.Height != _height)
        {
            _surface.Resize(new global::Windows.Graphics.SizeInt32(_width, _height));
        }

        using var drawing = CanvasComposition.CreateDrawingSession(_surface);
        drawing.Clear(default(Color));
        drawing.DrawImage(_drawing);
        Visual.Size = new(_width, _height);
        Visual.IsVisible = true;
    }

    public void DrawOnto(CompositionInk target, float x, float y, float opacity = 1)
    {
        if (_drawing is not null && _visual is { IsVisible: true } && opacity > 0)
            target.DrawImage(_drawing, x, y, opacity);
    }

    public byte[] CopyPixels()
    {
        using var target = new CanvasRenderTarget(DesktopRendering.Context.Device, _width, _height, 96);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(default(Color));
            if (_drawing is not null) drawing.DrawImage(_drawing);
        }
        return target.GetPixelBytes();
    }

    public void Clear()
    {
        _drawing?.Dispose();
        _drawing = null;
        if (_visual is not null) _visual.IsVisible = false;
    }

    public void Dispose()
    {
        Clear();
        if (_parent is not null && _visual is not null) _parent.Children.Remove(_visual);
        _visual?.Dispose();
        _brush?.Dispose();
        _surface?.Dispose();
        _parent = null;
        _visual = null;
        _brush = null;
        _surface = null;
    }
}

public sealed class CompositionInk
{
    private static readonly ConditionalWeakTable<DesktopItemVisual, Dictionary<(int Width, int Height), CanvasBitmap>> Icons = new();
    private readonly CanvasDrawingSession _drawing;

    internal CompositionInk(CanvasDrawingSession drawing) => _drawing = drawing;

    public static Color ColorOf(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private static Rect RectOf(Win32.Rect bounds) => new(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    public static byte[] RenderPixels(int width, int height, Action<CompositionInk> paint)
    {
        using var target = new CanvasRenderTarget(DesktopRendering.Context.Device, width, height, 96);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(default(Color));
            paint(new CompositionInk(drawing));
        }
        return target.GetPixelBytes();
    }

    public void DrawRoundedClipped(Win32.Rect bounds, float radius, Action draw)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var geometry = CanvasGeometry.CreateRoundedRectangle(
            DesktopRendering.Context.Device, RectOf(bounds), radius, radius);
        using var layer = _drawing.CreateLayer(1, geometry);
        draw();
    }

    public void DrawClipped(Win32.Rect bounds, float topFade, float bottomFade, Action draw)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        if (topFade <= 0 && bottomFade <= 0)
        {
            using var clip = _drawing.CreateLayer(1, RectOf(bounds));
            draw();
            return;
        }

        // Only the alpha of this brush is used, as the opacity mask of the icon layer.
        float top = Math.Min(14f / bounds.Height, 0.5f);
        float bottom = Math.Min(24f / bounds.Height, 0.5f);
        static CanvasGradientStop Stop(float position, float fade) => new()
        {
            Position = position,
            Color = Color.FromArgb((byte)MathF.Round(255 * (1 - fade)), 255, 255, 255),
        };
        CanvasGradientStop[] stops = [Stop(0, topFade), Stop(top, 0), Stop(1 - bottom, 0), Stop(1, bottomFade)];
        using var mask = new CanvasLinearGradientBrush(DesktopRendering.Context.Device, stops)
        {
            StartPoint = new(0, bounds.Top),
            EndPoint = new(0, bounds.Bottom),
        };
        using var layer = _drawing.CreateLayer(mask, RectOf(bounds));
        draw();
    }

    public void Fill(Win32.Rect bounds, uint argb, float radius = 0) =>
        _drawing.FillRoundedRectangle(RectOf(bounds), radius, radius, ColorOf(argb));

    public void FillRoundedF(float x, float y, float width, float height, float radius, uint argb) =>
        _drawing.FillRoundedRectangle(new Rect(x, y, width, height), radius, radius, ColorOf(argb));

    public void DrawCircle(float cx, float cy, float radius, uint argb) =>
        _drawing.FillCircle(cx, cy, radius, ColorOf(argb));

    public static Vector2[] CreateSquirclePoints(float x, float y, float width, float height,
        float radius, float exponent = 4f, int segmentsPerCorner = 20)
    {
        float span = MathF.Min(radius * 1.15f, MathF.Min(width, height) * 0.5f);
        float p = 2f / MathF.Max(2f, exponent);
        int perCorner = Math.Max(4, segmentsPerCorner);
        var points = new Vector2[perCorner * 4];
        int index = 0;

        // Top-right, bottom-right, bottom-left, top-left in clockwise order.
        void AddCorner(float cx, float cy, float sx, float sy, bool reverse)
        {
            for (int i = 0; i < perCorner; i++)
            {
                double t = (reverse ? (perCorner - 1 - i) : i) * (Math.PI * 0.5) / (perCorner - 1);
                float cos = (float)Math.Cos(t);
                float sin = (float)Math.Sin(t);
                float dx = MathF.Pow(MathF.Max(0f, cos), p) * span;
                float dy = MathF.Pow(MathF.Max(0f, sin), p) * span;
                points[index++] = new(cx + sx * dx, cy + sy * dy);
            }
        }

        AddCorner(x + width - span, y + span, 1, -1, reverse: true);       // Top-right: top -> right
        AddCorner(x + width - span, y + height - span, 1, 1, reverse: false); // Bottom-right: right -> bottom
        AddCorner(x + span, y + height - span, -1, 1, reverse: true);       // Bottom-left: bottom -> left
        AddCorner(x + span, y + span, -1, -1, reverse: false);              // Top-left: left -> top
        return points;
    }

    public static CanvasGeometry CreateSquircleGeometry(ICanvasResourceCreator creator, float x, float y,
        float width, float height, float radius, float exponent = 4f, int segmentsPerCorner = 20)
    {
        var points = CreateSquirclePoints(x, y, width, height, radius, exponent, segmentsPerCorner);
        using var builder = new CanvasPathBuilder(creator);
        builder.BeginFigure(points[0]);
        for (int i = 1; i < points.Length; i++) builder.AddLine(points[i]);
        builder.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(builder);
    }

    public static byte[] CreateSquircleShadowPixels(int totalWidth, int totalHeight,
        float pillLeft, float pillTop, float pillWidth, float pillHeight, float radius, float scale)
    {
        var device = DesktopRendering.Context.Device;
        using var target = new CanvasRenderTarget(device, totalWidth, totalHeight, 96);
        using var mask = new CanvasCommandList(device);
        using (var maskDrawing = mask.CreateDrawingSession())
        {
            using var cutout = CreateSquircleGeometry(device, pillLeft, pillTop, pillWidth, pillHeight, radius);
            maskDrawing.FillGeometry(cutout, Color.FromArgb(255, 255, 255, 255));
        }

        void RenderShadowLayer(CanvasDrawingSession session, float offsetY, float spread, float blurSigma, float alpha)
        {
            using var source = new CanvasCommandList(device);
            using (var sourceDrawing = source.CreateDrawingSession())
            {
                float sx = pillLeft - spread;
                float sy = pillTop - spread + offsetY;
                float sw = MathF.Max(1f, pillWidth + spread * 2f);
                float sh = MathF.Max(1f, pillHeight + spread * 2f);
                float sr = MathF.Max(0f, radius + spread);
                using var shape = CreateSquircleGeometry(device, sx, sy, sw, sh, sr);
                sourceDrawing.FillGeometry(shape, Color.FromArgb((byte)MathF.Round(255f * alpha), 0, 0, 0));
            }
            using var blur = new GaussianBlurEffect
            {
                Source = source,
                BlurAmount = MathF.Max(0.5f, blurSigma),
                BorderMode = EffectBorderMode.Soft,
                Optimization = EffectOptimization.Balanced,
            };
            session.DrawImage(blur);
        }

        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(default(Color));
            // 0 12px 36px -4px rgba(0,0,0,0.25)
            RenderShadowLayer(drawing, 12f * scale, -4f * scale, 18f * scale, 0.25f);
            // 0 4px 20px -2px rgba(0,0,0,0.30)
            RenderShadowLayer(drawing, 4f * scale, -2f * scale, 10f * scale, 0.30f);
            // Keep the interior clear so HostBackdropBrush samples un-darkened wallpaper/apps.
            drawing.DrawImage(mask, 0, 0, new Rect(0, 0, totalWidth, totalHeight), 1f,
                CanvasImageInterpolation.Linear, CanvasComposite.DestinationOut);
        }
        return target.GetPixelBytes();
    }

    public void FillSquircle(float x, float y, float width, float height, float radius, uint argb)
    {
        using var geometry = CreateSquircleGeometry(DesktopRendering.Context.Device, x, y, width, height, radius);
        _drawing.FillGeometry(geometry, ColorOf(argb));
    }

    public void StrokeSquircleGradient(float x, float y, float width, float height, float radius,
        float thickness, uint topLeftArgb, uint midArgb, uint bottomRightArgb)
    {
        var device = DesktopRendering.Context.Device;
        using var geometry = CreateSquircleGeometry(device, x, y, width, height, radius);
        CanvasGradientStop[] stops =
        [
            new() { Position = 0f, Color = ColorOf(topLeftArgb) },
            new() { Position = 0.48f, Color = ColorOf(midArgb) },
            new() { Position = 1f, Color = ColorOf(bottomRightArgb) },
        ];
        using var brush = new CanvasLinearGradientBrush(device, stops)
        {
            StartPoint = new(x, y),
            EndPoint = new(x + width, y + height),
        };
        _drawing.DrawGeometry(geometry, brush, thickness);
    }

    public void StrokeSquircleTopHighlight(float x, float y, float width, float height, float radius,
        float thickness, uint topArgb)
    {
        var device = DesktopRendering.Context.Device;
        using var geometry = CreateSquircleGeometry(device, x, y, width, height, radius);
        CanvasGradientStop[] stops =
        [
            new() { Position = 0f, Color = ColorOf(topArgb) },
            new() { Position = 0.28f, Color = ColorOf(topArgb & 0x00FFFFFFu) },
            new() { Position = 1f, Color = ColorOf(topArgb & 0x00FFFFFFu) },
        ];
        using var brush = new CanvasLinearGradientBrush(device, stops)
        {
            StartPoint = new(x, y),
            EndPoint = new(x, y + height),
        };
        _drawing.DrawGeometry(geometry, brush, thickness);
    }

    public void Line(Vector2 from, Vector2 to, float thickness, uint argb, bool roundCap = false)
    {
        if (!roundCap)
        {
            _drawing.DrawLine(from, to, ColorOf(argb), thickness);
            return;
        }
        using var style = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        _drawing.DrawLine(from, to, ColorOf(argb), thickness, style);
    }

    public void Stroke(Win32.Rect bounds, float radius, float thickness, uint argb) =>
        _drawing.DrawRoundedRectangle(RectOf(bounds), radius, radius, ColorOf(argb), thickness);

    public void Stroke(float x, float y, float width, float height, float radius, float thickness, uint argb)
    {
        if (width <= 0 || height <= 0 || thickness <= 0) return;
        _drawing.DrawRoundedRectangle(new Rect(x, y, width, height), radius, radius, ColorOf(argb), thickness);
    }

    internal void DrawImage(ICanvasImage image, float x, float y, float opacity)
    {
        if (opacity >= 1)
        {
            _drawing.DrawImage(image, x, y);
            return;
        }
        using var layer = _drawing.CreateLayer(opacity);
        _drawing.DrawImage(image, x, y);
    }

    public void DrawText(string text, Win32.Rect bounds, float size, int weight, uint argb,
        bool centered = false, bool middle = false, bool wrap = false, int shadow = 0,
        uint shadowColor = 0xB0000000, string family = "Segoe UI", double lineHeight = double.NaN,
        bool rightAligned = false)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || text.Length == 0) return;
        using var layout = Layout(text, bounds, size, weight, centered, wrap, family, lineHeight, rightAligned);
        float y = bounds.Top + (middle ? (float)Math.Max(0, (bounds.Height - layout.LayoutBounds.Height) / 2) : 0);
        using var clip = _drawing.CreateLayer(1, RectOf(bounds));
        if (shadow > 0) _drawing.DrawTextLayout(layout, bounds.Left + shadow, y + shadow, ColorOf(shadowColor));
        _drawing.DrawTextLayout(layout, bounds.Left, y, ColorOf(argb));
    }

    public int MeasureWrappedTextHeight(string text, Win32.Rect bounds, DesktopIconFont font)
    {
        using var layout = Layout(text, bounds, font.PixelSize, font.Weight, true, true, font.Family);
        return (int)Math.Ceiling(layout.LayoutBounds.Height);
    }

    public static int MeasureLabelWidth(string text, Win32.Rect bounds, int size, int weight)
    {
        using var layout = Layout(text, bounds, size, weight, false, false, "Segoe UI");
        return Math.Min(bounds.Width, (int)Math.Ceiling(layout.LayoutBounds.Width));
    }

    public Win32.Rect MeasureIconCaption(string text, Win32.Rect bounds, DesktopIconFont font)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || text.Length == 0) return default;
        using var layout = Layout(text, bounds, font.PixelSize, font.Weight, true, true, font.Family, font.LineHeight);
        int width = Math.Min(bounds.Width, (int)Math.Ceiling(layout.LayoutBounds.Width));
        int height = Math.Min(bounds.Height, (int)Math.Ceiling(layout.LayoutBounds.Height));
        return new(bounds.Left + (bounds.Width - width) / 2, bounds.Top, width, height);
    }

    private static CanvasTextLayout Layout(string text, Win32.Rect bounds, double size, int weight,
        bool centered, bool wrap, string family, double lineHeight = double.NaN, bool rightAligned = false)
    {
        using var format = new CanvasTextFormat
        {
            FontFamily = family, FontSize = (float)size, FontWeight = new() { Weight = (ushort)weight },
            HorizontalAlignment = centered ? CanvasHorizontalAlignment.Center :
                rightAligned ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left,
            WordWrapping = wrap ? CanvasWordWrapping.Wrap : CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
            TrimmingSign = CanvasTrimmingSign.Ellipsis,
        };
        if (!double.IsNaN(lineHeight))
        {
            format.LineSpacing = (float)lineHeight;
            format.LineSpacingBaseline = (float)(lineHeight * 0.8);
        }
        return new CanvasTextLayout(DesktopRendering.Context.Device, text, format,
            Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
    }

    internal void DrawBitmap(CanvasBitmap bitmap, Win32.Rect bounds, float opacity = 1) =>
        _drawing.DrawImage(bitmap, RectOf(bounds),
            new Rect(0, 0, bitmap.Size.Width, bitmap.Size.Height), opacity, CanvasImageInterpolation.HighQualityCubic);

    public void DrawIcon(DesktopItemVisual icon, Win32.Rect bounds, float opacity = 1)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || icon.IsInvalid || icon.IsClosed) return;
        var variants = Icons.GetOrCreateValue(icon);
        if (icon.ReliefPixels is { } pixels)
        {
            int side = (int)Math.Sqrt(pixels.Length / 4);
            if (!variants.TryGetValue((side, side), out var rendered))
            {
                rendered = CreateBitmap(pixels, side, side, CanvasAlphaMode.Premultiplied);
                variants.Add((side, side), rendered);
            }
            int pad = (int)Math.Round(bounds.Width * IconRelief.PaddingRatio);
            DrawBitmap(rendered, new(bounds.Left - pad, bounds.Top - pad,
                bounds.Width + 2 * pad, bounds.Height + 2 * pad), opacity);
            return;
        }
        var size = (bounds.Width, bounds.Height);
        if (!variants.TryGetValue(size, out var bitmap))
        {
            bitmap = CreateBitmap(icon, size.Width, size.Height);
            variants.Add(size, bitmap);
        }

        DrawBitmap(bitmap, bounds, opacity);
    }

    internal static CanvasBitmap CreateBitmap(byte[] pixels, int width, int height, CanvasAlphaMode alpha) =>
        CanvasBitmap.CreateFromBytes(DesktopRendering.Context.Device, pixels, width, height,
            global::Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96, alpha);

    private static unsafe CanvasBitmap CreateBitmap(DesktopItemVisual icon, int width, int height)
    {
        int stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        fixed (byte* buffer = pixels)
        {
            WicIcons.WriteStraightAlpha(WicIcons.GetThreadFactory(), icon.Icon, (uint)width, (uint)height,
                (uint)stride, (uint)pixels.Length, (nint)buffer);
        }
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            for (int channel = 0; channel < 3; channel++)
                pixels[i + channel] = (byte)((pixels[i + channel] * alpha + 127) / 255);
        }
        return CreateBitmap(pixels, width, height, CanvasAlphaMode.Premultiplied);
    }
}
