using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed class CompositionCanvas : Control, IDisposable
{
    private DrawingGroup? _drawing;
    private List<TextLayout> _text = [];

    public bool NeedsRedraw => _drawing is null;

    public void Draw(int width, int height, Action<CompositionInk> paint)
    {
        var drawing = new DrawingGroup();
        drawing.ClipGeometry = new RectangleGeometry(new Rect(0, 0, width, height));
        var text = new List<TextLayout>();
        try
        {
            using var ink = new CompositionInk(drawing, text);
            paint(ink);
        }
        catch
        {
            foreach (var layout in text) layout.Dispose();
            throw;
        }
        ReleaseText();
        _text = text;
        Width = width;
        Height = height;
        _drawing = drawing;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) => _drawing?.Draw(context);

    public void Clear()
    {
        _drawing = null;
        ReleaseText();
        InvalidateVisual();
    }

    private void ReleaseText()
    {
        foreach (var layout in _text) layout.Dispose();
        _text.Clear();
    }

    public void Dispose() => Clear();
}

public sealed class CompositionInk : IDisposable
{
    private static readonly ConditionalWeakTable<DesktopItemVisual, Dictionary<PixelSize, Bitmap>> Icons = new();
    private readonly DrawingGroup _drawing;
    private DrawingContext? _context;

    private DrawingContext Context
    {
        get
        {
            if (_context is not null) return _context;
            var group = new DrawingGroup();
            _drawing.Children.Add(group);
            return _context = group.Open();
        }
    }
    private readonly List<TextLayout> _text;

    internal CompositionInk(DrawingGroup drawing, List<TextLayout> text)
    {
        _drawing = drawing;
        _text = text;
    }

    public static ISolidColorBrush Brush(uint argb) => new SolidColorBrush(Color.FromUInt32(argb));
    private static Rect RectOf(Win32.Rect bounds) => new(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    public void Fill(Win32.Rect bounds, uint argb, float radius = 0) =>
        Context.DrawGeometry(Brush(argb), null, RoundedRectOf(bounds, radius));

    public void Line(Vector2 from, Vector2 to, float thickness, uint argb) =>
        Context.DrawLine(new Pen(Brush(argb), thickness), new(from.X, from.Y), new(to.X, to.Y));

    public void Stroke(Win32.Rect bounds, float radius, float thickness, uint argb) =>
        Context.DrawGeometry(null, new Pen(Brush(argb), thickness), RoundedRectOf(bounds, radius));

    private static RectangleGeometry RoundedRectOf(Win32.Rect bounds, float radius) =>
        new(RectOf(bounds)) { RadiusX = radius, RadiusY = radius };

    public void Dispose()
    {
        _context?.Dispose();
        _context = null;
    }

    public void DrawText(string text, Win32.Rect bounds, float size, int weight, uint argb,
        bool centered = false, bool middle = false, bool wrap = false, int shadow = 0,
        uint shadowColor = 0xB0000000, string family = "Segoe UI", double lineHeight = double.NaN)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || text.Length == 0) return;
        var layout = Layout(text, bounds, size, weight, argb, centered, wrap, family, lineHeight);
        _text.Add(layout);
        double y = bounds.Top + (middle ? Math.Max(0, (bounds.Height - layout.Height) / 2) : 0);
        using (Context.PushClip(RectOf(bounds)))
        {
            if (shadow > 0)
            {
                var shadowLayout = Layout(text, bounds, size, weight, shadowColor, centered, wrap, family, lineHeight);
                _text.Add(shadowLayout);
                shadowLayout.Draw(Context, new(bounds.Left + shadow, y + shadow));
            }
            layout.Draw(Context, new(bounds.Left, y));
        }
    }

    public int MeasureWrappedTextHeight(string text, Win32.Rect bounds, DesktopIconFont font)
    {
        using var layout = Layout(text, bounds, font.PixelSize, font.Weight, 0xFFFFFFFF, true, true, font.Family);
        return (int)Math.Ceiling(layout.Height);
    }

    private static TextLayout Layout(string text, Win32.Rect bounds, double size, int weight, uint argb,
        bool centered, bool wrap, string family, double lineHeight = double.NaN) =>
        new(text, new Typeface(new FontFamily(family), weight: (FontWeight)weight), size, Brush(argb),
            centered ? TextAlignment.Center : TextAlignment.Left, wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming.CharacterEllipsis, maxWidth: Math.Max(1, bounds.Width),
            maxHeight: Math.Max(1, bounds.Height), lineHeight: lineHeight, maxLines: wrap ? 0 : 1);

    public void DrawIcon(DesktopItemVisual icon, Win32.Rect bounds, float opacity = 1)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || icon.IsInvalid || icon.IsClosed) return;
        var size = new PixelSize(bounds.Width, bounds.Height);
        var variants = Icons.GetOrCreateValue(icon);
        if (!variants.TryGetValue(size, out var bitmap))
        {
            bitmap = CreateBitmap(icon, size);
            variants.Add(size, bitmap);
        }

        // Keep the recorded vector commands in paint order around native bitmap draws.
        // ImageDrawing replays directly into the real render context without a tiled brush.
        Dispose();
        var image = new ImageDrawing { ImageSource = bitmap, Rect = RectOf(bounds) };
        if (opacity >= 1)
        {
            _drawing.Children.Add(image);
        }
        else
        {
            var group = new DrawingGroup { Opacity = opacity, Children = { image } };
            _drawing.Children.Add(group);
        }
    }

    private static unsafe Bitmap CreateBitmap(DesktopItemVisual icon, PixelSize size)
    {
        int stride = checked(size.Width * 4);
        var pixels = new byte[checked(stride * size.Height)];
        nint factory = WicIcons.CreateFactory();
        try
        {
            fixed (byte* buffer = pixels)
            {
                WicIcons.WriteStraightAlpha(factory, icon.Icon, (uint)size.Width, (uint)size.Height,
                    (uint)stride, (uint)pixels.Length, (nint)buffer);
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (nint)buffer,
                    size, new(96, 96), stride);
            }
        }
        finally { ComVtbl.Release(factory); }
    }
}
