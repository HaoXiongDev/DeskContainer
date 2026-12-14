using System.Numerics;
using DeskContainer.Core.DynamicIsland;
using DeskContainer.Windows;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;

namespace DeskContainer.App.DynamicIsland;

internal sealed class IslandMediaPreview : IDisposable
{
    public const int CompactWidth = 254;
    public const int CompactHeight = 38;
    public const int ExpandedWidth = 414;
    public const int ExpandedHeight = 158;
    private const string Title = "Fluent Horizon (Apple Mix)";
    private readonly CompositionCanvas _compact = new();
    private readonly CompositionCanvas _expanded = new();
    private readonly List<ShapeVisual> _bars = [];
    private readonly List<IDisposable> _resources = [];
    private readonly List<CompositionEffectBrush> _blur = [];
    private readonly ContainerVisual _parent;
    private (uint Dpi, IslandThemeTokens Tokens, bool Reduced)? _cache;
    private float _scale;

    public IslandMediaPreview(ContainerVisual parent)
    {
        _parent = parent;
        _compact.Attach(parent);
        _expanded.Attach(parent);
    }

    public void Render(Vector2 shell, uint dpi, IslandThemeTokens tokens, bool reduced, float mix)
    {
        if (_cache != (dpi, tokens, reduced))
        {
            _scale = dpi / 96f;
            _compact.Draw(Px(CompactWidth), Px(CompactHeight), ink =>
            {
                Artwork(ink, 10, 8, 22, 5, 12);
                ink.DrawTextAligned(Title, Box(41, 0, 173, 38), 12.5f * _scale, 500, tokens.TextPrimaryArgb);
            });
            _expanded.Draw(Px(ExpandedWidth), Px(ExpandedHeight), ink => DrawExpanded(ink, tokens));
            CreateSpectrum(tokens.AccentArgb, reduced);
            if (_cache is null)
            {
                AttachBlur(_compact.Visual);
                AttachBlur(_expanded.Visual);
            }
            _cache = (dpi, tokens, reduced);
        }

        Place(_compact.Visual, shell, 1 - mix, 0);
        Place(_expanded.Visual, shell, mix, 1);
    }

    private void AttachBlur(SpriteVisual visual)
    {
        var source = new CompositionEffectSourceParameter("Content");
        using var blur = new GaussianBlurEffect { Name = "Entrance", Source = source, BlurAmount = 0 };
        using var factory = visual.Compositor.CreateEffectFactory(blur, new[] { "Entrance.BlurAmount" });
        var brush = factory.CreateBrush();
        brush.SetSourceParameter("Content", visual.Brush);
        visual.Brush = brush;
        _blur.Add(brush);
    }

    private void Place(SpriteVisual visual, Vector2 shell, float opacity, int index)
    {
        visual.IsVisible = opacity > 0;
        if (!visual.IsVisible) return;
        visual.CenterPoint = new Vector3(visual.Size / 2, 0);
        visual.Offset = new Vector3((shell - visual.Size) / 2, 0);
        // Apple blur + scale crossfade: content materializes alongside the shell morph.
        float scale = 0.92f + 0.08f * opacity;
        visual.Scale = new Vector3(scale, scale, 1f);
        visual.Opacity = opacity;
        _blur[index].Properties.InsertScalar("Entrance.BlurAmount", 6 * _scale * (1 - opacity));
    }

    private void CreateSpectrum(uint color, bool reduced)
    {
        ClearSpectrum();
        var compositor = _parent.Compositor;
        using var ease = compositor.CreateCubicBezierEasingFunction(new(0.42f, 0), new(0.58f, 1));
        int[] delays = [0, 140, 280, 80];
        int[] heights = [6, 14, 9, 12];
        for (int i = 0; i < 4; i++)
        {
            var bar = compositor.CreateShapeVisual();
            _bars.Add(bar);
            _compact.Visual.Children.InsertAtTop(bar);
            bar.Size = new Vector2(2.5f, 14) * _scale;
            bar.Offset = new Vector3((223.5f + i * 5) * _scale, 12 * _scale, 0);
            bar.CenterPoint = new Vector3(bar.Size / 2, 0);
            bar.Scale = new Vector3(1, heights[i] / 14f, 1);
            var geometry = compositor.CreateRoundedRectangleGeometry();
            geometry.Size = bar.Size;
            geometry.CornerRadius = new Vector2(1.25f * _scale);
            var shape = compositor.CreateSpriteShape(geometry);
            var brush = compositor.CreateColorBrush(CompositionInk.ColorOf(color));
            _resources.Add(shape);
            _resources.Add(geometry);
            _resources.Add(brush);
            shape.FillBrush = brush;
            bar.Shapes.Add(shape);
            if (reduced) continue;
            using var wave = compositor.CreateScalarKeyFrameAnimation();
            wave.Duration = TimeSpan.FromMilliseconds(850);
            wave.DelayTime = TimeSpan.FromMilliseconds(delays[i]);
            wave.IterationBehavior = AnimationIterationBehavior.Forever;
            wave.InsertKeyFrame(0, 4f / 14);
            wave.InsertKeyFrame(0.5f, 1, ease);
            wave.InsertKeyFrame(1, 4f / 14, ease);
            bar.StartAnimation("Scale.Y", wave);
        }
    }

    private int Px(float value) => (int)MathF.Round(value * _scale);
    private Win32.Rect Box(float x, float y, float w, float h) => new(Px(x), Px(y), Px(w), Px(h));
    private Vector2 Point(float x, float y) => new(x * _scale, y * _scale);

    private void Artwork(CompositionInk ink, int x, int y, int size, int radius, int glyph)
    {
        ink.FillLinearGradient(Box(x, y, size, size), Px(radius), 0xFF0284C7, 0xFF4F46E5);
        Vector2 Note(float u, float v) => Point(x + (size - glyph) / 2 + u * glyph / 24, y + (size - glyph) / 2 + v * glyph / 24);
        ink.FillPolygon([Note(9, 18), Note(9, 5), Note(21, 3), Note(21, 16)], 0xFFFFFFFF);
        ink.FillCircle(Note(6, 18), glyph * _scale / 8, 0xFFFFFFFF);
        ink.FillCircle(Note(18, 16), glyph * _scale / 8, 0xFFFFFFFF);
    }

    private void DrawExpanded(CompositionInk ink, IslandThemeTokens theme)
    {
        uint secondary = theme.TextTertiaryArgb;
        uint primary = theme.TextPrimaryArgb;
        if (!theme.HighContrast)
            ink.FillRadialGradient(Box(0, 0, ExpandedWidth, ExpandedHeight), Point(58, 41), 232 * _scale, 0x3060CDFF);
        Artwork(ink, 17, 15, 52, 8, 24);
        ink.DrawTextAligned("Windows Audio · GSMTC", Box(81, 23, 260, 16), 11 * _scale, 400, secondary);
        ink.DrawTextAligned(Title, Box(81, 38, 268, 20), 14 * _scale, 600, primary);
        ink.Line(Point(377, 43), Point(381, 39), 1.25f * _scale, primary);
        ink.Line(Point(381, 39), Point(385, 43), 1.25f * _scale, primary);
        ink.Fill(Box(19, 73, 380, 4), theme.SliderTrackArgb, 2 * _scale);
        ink.FillCircle(Point(150, 75), 6 * _scale, theme.SurfaceFallbackArgb);
        ink.FillCircle(Point(150, 75), 3.5f * _scale, theme.AccentArgb);
        ink.DrawTextAligned("1:16", Box(17, 82, 60, 16), 10.5f * _scale, 400, secondary);
        ink.DrawTextAligned("-2:28", Box(337, 82, 60, 16), 10.5f * _scale, 400, secondary, rightAligned: true);
        ink.DrawTextAligned("点击卡片即可收起", Box(17, 109, 139, 20), 11 * _scale, 400, secondary);
        ink.Fill(Box(228, 101, 36, 36), theme.AccentArgb, 5 * _scale);
        ink.Fill(Box(242, 114, 3, 10), theme.AccentTextArgb);
        ink.Fill(Box(247, 114, 3, 10), theme.AccentTextArgb);
        foreach (int direction in new[] { -1, 1 })
        {
            int x = 246 + direction * 40;
            ink.FillPolygon([Point(x - direction * 4, 114), Point(x + direction * 2, 119), Point(x - direction * 4, 124)], primary);
            ink.Line(Point(x + direction * 4, 114), Point(x + direction * 4, 124), 1.25f * _scale, primary);
        }
        ink.Fill(Box(190, 144, 34, 3.5f), theme.SliderTrackArgb, 1.75f * _scale);
    }

    public void Hide()
    {
        _compact.Visual.IsVisible = false;
        _expanded.Visual.IsVisible = false;
    }

    private void ClearSpectrum()
    {
        _compact.Visual.Children.RemoveAll();
        foreach (var bar in _bars) bar.Dispose();
        foreach (var resource in _resources) resource.Dispose();
        _bars.Clear();
        _resources.Clear();
    }

    public void Dispose()
    {
        ClearSpectrum();
        foreach (var effect in _blur) effect.Dispose();
        _compact.Dispose();
        _expanded.Dispose();
    }
}
