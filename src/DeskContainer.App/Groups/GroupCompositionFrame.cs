using System.ComponentModel;
using System.Numerics;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Composition;

namespace DeskContainer.App;

internal sealed class GroupCompositionFrame : IDisposable
{
    private readonly DesktopSurfaceWindow _surface;
    private readonly ContainerVisual _card;
    private readonly CompositionRoundedRectangleGeometry _cardGeometry;
    private readonly CompositionGeometricClip _clip;
    private readonly SpriteVisual _body, _header, _horizontal, _vertical, _contact, _scrim, _ripple;
    private readonly CompositionRadialGradientBrush _horizontalBrush, _verticalBrush, _contactBrush, _scrimBrush, _rippleBrush;
    private readonly ShapeVisual _halo, _outline;
    private readonly CompositionSpriteShape _haloShape, _outlineShape;
    private readonly CompositionRoundedRectangleGeometry _haloGeometry, _outlineGeometry;
    private readonly CompositionColorBrush _bodyBrush, _headerBrush, _haloBrush, _outlineBrush;
    private readonly CompositionCanvas _ghost = new(), _badge = new();
    private readonly CompositionCanvas _badgeBackGlyph = new(), _badgeFrontGlyph = new();
    internal readonly CompositionCanvas Header = new(), Content = new();
    private Win32.Rect _windowBounds, _windowRegion;
    private uint _border;
    private float _radius;
    private bool _ghostDirty = true;
    private (bool Light, uint Dpi, string Title, int Count, string? M0, string? M1, string? M2) _ghostKey;
    private (GroupDropCue Cue, uint Dpi, bool Light, int Incoming, int Total, int Width) _badgeKey;
    private int _badgeWidth, _badgeHeight;
    private GroupDropCue _lastCue;

    public GroupCompositionFrame(DesktopSurfaceWindow surface)
    {
        _surface = surface;
        var compositor = surface.Surface.Compositor;
        _card = compositor.CreateContainerVisual();
        _cardGeometry = compositor.CreateRoundedRectangleGeometry();
        _clip = compositor.CreateGeometricClip(_cardGeometry);
        _card.Clip = _clip;
        _bodyBrush = compositor.CreateColorBrush();
        _headerBrush = compositor.CreateColorBrush();
        _haloBrush = compositor.CreateColorBrush();
        _outlineBrush = compositor.CreateColorBrush();
        _body = Sprite(_bodyBrush);
        _header = Sprite(_headerBrush);
        (_horizontal, _horizontalBrush) = Gradient();
        (_vertical, _verticalBrush) = Gradient();
        Content.Attach(_card);
        Header.Attach(_card);
        (_scrim, _scrimBrush) = Gradient();
        (_ripple, _rippleBrush) = Gradient();
        _ghost.Attach(_card);
        (_contact, _contactBrush) = Gradient();
        (_halo, _haloGeometry, _haloShape) = Outline(_haloBrush);
        (_outline, _outlineGeometry, _outlineShape) = Outline(_outlineBrush);
        _badge.Attach(_card);
        _badgeBackGlyph.Attach(_badge.Visual);
        _badgeFrontGlyph.Attach(_badge.Visual);
        surface.Surface.Children.InsertAtTop(_card);

        SpriteVisual Sprite(CompositionBrush brush)
        {
            var sprite = compositor.CreateSpriteVisual();
            sprite.Brush = brush;
            _card.Children.InsertAtTop(sprite);
            return sprite;
        }

        (SpriteVisual, CompositionRadialGradientBrush) Gradient()
        {
            var brush = compositor.CreateRadialGradientBrush();
            for (int i = 0; i < 4; i++) brush.ColorStops.Add(compositor.CreateColorGradientStop());
            var sprite = Sprite(brush);
            sprite.IsVisible = false;
            return (sprite, brush);
        }

        (ShapeVisual, CompositionRoundedRectangleGeometry, CompositionSpriteShape) Outline(CompositionColorBrush brush)
        {
            var geometry = compositor.CreateRoundedRectangleGeometry();
            var shape = compositor.CreateSpriteShape(geometry);
            shape.StrokeBrush = brush;
            var visual = compositor.CreateShapeVisual();
            visual.Shapes.Add(shape);
            _card.Children.InsertAtTop(visual);
            return (visual, geometry, shape);
        }
    }

    public static uint Argb(uint colorRef, int alpha = 255) =>
        (uint)alpha << 24 | (colorRef & 255) << 16 | (colorRef & 0xFF00) | (colorRef >> 16 & 255);

    public void Present(Win32.Rect canvas, float left, float top, float width, float height, float scale,
        int headerHeight, float progress, float radius, float opacity, uint body, uint header, uint border,
        float ghostProgress, float contentDimOpacity, float contentDimScale, float headerOpacity,
        float outlineThickness, uint haloColor, float haloThickness, float haloOpacity,
        float regionLeft, float regionTop, float regionWidth, float regionHeight)
    {
        if (MathF.Abs(scale - 1f) < 0.0001f && ghostProgress <= 0.001f)
        {
            left = MathF.Round(left);
            top = MathF.Round(top);
        }

        Place(_card, left, top, width, height);
        _card.Scale = new(scale, scale, 1);
        _card.Opacity = opacity;
        _radius = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        _cardGeometry.Size = new(width, height);
        _cardGeometry.CornerRadius = new(_radius);

        float contentFade = Math.Clamp(1f - ghostProgress * 1.6f, 0, 1);
        float bodyHeight = Math.Max(0, height - headerHeight);
        Place(_header, 0, 0, width, Math.Min(headerHeight, height));
        Place(_body, 0, headerHeight, width, bodyHeight);
        _headerBrush.Color = CompositionInk.ColorOf(header);
        _bodyBrush.Color = CompositionInk.ColorOf(body);
        _header.Opacity = contentFade * headerOpacity;
        _body.Opacity = contentFade;
        Header.Visual.Opacity = _header.Opacity;

        float contentScale = (0.94f + 0.06f * progress) * contentDimScale;
        Content.Visual.Offset = new(width * (1 - contentScale) / 2,
            headerHeight + bodyHeight * (1 - contentDimScale) / 2, 0);
        Content.Visual.Scale = new(contentScale, contentScale, 1);
        Content.Visual.Opacity = progress * contentDimOpacity * contentFade;

        _border = border;
        _halo.IsVisible = haloColor != 0 && haloOpacity > 0.01f;
        if (_halo.IsVisible)
        {
            _halo.Opacity = haloOpacity;
            _haloBrush.Color = CompositionInk.ColorOf(haloColor);
            UpdateOutline(_halo, _haloGeometry, _haloShape, width, height, haloThickness / scale);
        }
        UpdateOutline(_outline, _outlineGeometry, _outlineShape, width, height, outlineThickness / scale);

        UpdateWindow(canvas, regionLeft, regionTop, regionWidth, regionHeight);
    }

    private void UpdateOutline(ShapeVisual visual, CompositionRoundedRectangleGeometry geometry,
        CompositionSpriteShape shape, float width, float height, float thickness)
    {
        float inset = thickness / 2;
        visual.Size = new(width, height);
        geometry.Offset = new(inset);
        geometry.Size = new(Math.Max(0, width - thickness), Math.Max(0, height - thickness));
        geometry.CornerRadius = new(Math.Max(0, _radius - inset));
        shape.StrokeThickness = thickness;
    }

    private void UpdateWindow(Win32.Rect canvas, float left, float top, float width, float height)
    {
        if (!_windowBounds.Equals(canvas))
        {
            uint flags = canvas.Width == _windowBounds.Width && canvas.Height == _windowBounds.Height ? 0x0015u : 0x0014u;
            if (Win32.SetWindowPos(_surface.Handle, 0, canvas.Left, canvas.Top, canvas.Width, canvas.Height, flags) == 0)
                throw new Win32Exception("无法更新分组窗口位置。");
            _windowBounds = canvas;
        }

        int x = Math.Max(0, (int)MathF.Floor(left));
        int y = Math.Max(0, (int)MathF.Floor(top));
        int right = Math.Min(canvas.Width, (int)MathF.Ceiling(left + width));
        int bottom = Math.Min(canvas.Height, (int)MathF.Ceiling(top + height));
        var region = new Win32.Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
        if (_windowRegion.Equals(region)) return;
        nint handle = Win32.CreateRectRgn(region.Left, region.Top, region.Right, region.Bottom);
        if (handle == 0) throw new Win32Exception("无法创建分组窗口区域。");
        if (Win32.SetWindowRgn(_surface.Handle, handle, 1) == 0)
        {
            Win32.DeleteObject(handle);
            throw new Win32Exception("无法应用分组窗口区域。");
        }
        _windowRegion = region;
    }

    public void SetGhostState(float progress, string title, IReadOnlyList<string> members,
        Func<string, DesktopItemVisual?> findVisual, bool light, uint dpi, float width, float height)
    {
        _ghost.Visual.IsVisible = progress > 0.02f;
        if (!_ghost.Visual.IsVisible) return;
        int Scale(int size) => LayoutScale.ToPixels(size, dpi);
        int count = Math.Min(3, members.Count);
        var key = (light, dpi, title, members.Count,
            count > 0 ? members[0] : null, count > 1 ? members[1] : null, count > 2 ? members[2] : null);
        int baseWidth = Scale(156);
        int baseHeight = Scale(88);
        if (_ghostDirty || _ghostKey != key)
        {
            _ghostKey = key;
            _ghostDirty = false;
            uint foreground = light ? 0xFF1F1F1Fu : 0xFFF1F3F4u;
            _ghost.Draw(baseWidth, baseHeight, ink =>
            {
                var panel = new Win32.Rect(1, 1, baseWidth - 2, baseHeight - 2);
                ink.Fill(panel, light ? 0xEBFFFFFFu : 0xE21A212Eu, Scale(24));
                ink.Stroke(panel, Scale(24), 1.5f, light ? 0x800B57D0u : 0x8CA8C7FAu);
                int bubble = Scale(28), step = Scale(22), iconSize = Scale(18);
                int rowWidth = count == 0 ? 0 : bubble + (count - 1) * step;
                int x = (baseWidth - rowWidth) / 2;
                int y = baseHeight / 2 - Scale(21);
                for (int i = 0; i < count; i++)
                {
                    var bounds = new Win32.Rect(x + i * step, y, bubble, bubble);
                    ink.Fill(bounds, light ? 0x1F0F172Au : 0x24FFFFFFu, Scale(9));
                    ink.Stroke(bounds, Scale(9), 1, light ? 0x1F0F172Au : 0x29FFFFFFu);
                    var icon = new Win32.Rect(bounds.Left + (bubble - iconSize) / 2, y + (bubble - iconSize) / 2,
                        iconSize, iconSize);
                    if (findVisual(members[i]) is { } visual) ink.DrawIcon(visual, icon);
                    else ink.DrawText("·", icon, Scale(12), 600, foreground, centered: true, middle: true);
                }

                int textY = count > 0 ? y + bubble + Scale(6) : (baseHeight - Scale(22)) / 2;
                ink.DrawText($"{title} · {members.Count} 项", new(Scale(10), textY, baseWidth - Scale(20), Scale(22)),
                    Scale(12), 600, foreground, centered: true, middle: true);
            });
        }

        _ghost.Visual.Scale = new(width / baseWidth, height / baseHeight, 1);
        _ghost.Visual.Opacity = Math.Clamp((progress - 0.15f) / 0.7f, 0, 1);
    }

    public void InvalidateGhost() => _ghostDirty = true;

    public void SetSnapGlow(EdgeGlow? horizontal, EdgeGlow? vertical, float x, float y, float width, float height,
        float scale, int depth)
    {
        Draw(_horizontal, _horizontalBrush, horizontal);
        Draw(_vertical, _verticalBrush, vertical);

        void Draw(SpriteVisual target, CompositionRadialGradientBrush brush, EdgeGlow? glow)
        {
            target.IsVisible = glow.HasValue;
            if (glow is not { } edge) return;
            float origin = IsVertical(edge.Side) ? y : x;
            float along = (edge.Start + (edge.End - edge.Start) / 2f - origin) / scale;
            Glow(target, brush, width, height, edge.Side, along, depth,
                Math.Max(depth, (edge.End - edge.Start) / scale * 0.65f), edge.Intensity * 0.0055f);
        }
    }

    public void SetDropFeedback(GroupDropCue cue, GroupContact? contact, float x, float y,
        float width, float height, float scale, uint dpi, float progress,
        Win32.Point pointer, int incomingCount, int totalCount, bool light, long tickMs)
    {
        if (cue != GroupDropCue.None) _lastCue = cue;
        _contact.IsVisible = contact.HasValue;
        uint accent = light ? 0xFF0B57D0u : 0xFFA8C7FAu;
        _outlineBrush.Color = CompositionInk.ColorOf(cue == GroupDropCue.None ? _border : accent);
        int Scale(int size) => LayoutScale.ToPixels(size, dpi);
        if (contact is { } edge)
        {
            float origin = IsVertical(edge.Side) ? y : x;
            Glow(_contact, _contactBrush, width, height, edge.Side, (edge.Position - origin) / scale,
                Scale(16), Scale(72), 0.22f * (1f - 0.35f * progress));
        }

        _scrim.IsVisible = progress > 0.01f;
        if (_scrim.IsVisible)
        {
            Place(_scrim, 0, 0, width, height);
            _scrim.Opacity = progress;
            var center = new Vector2(Math.Clamp((pointer.X - x) / Math.Max(1f, scale), 0, width),
                Math.Clamp((pointer.Y - y) / Math.Max(1f, scale), 0, height));
            Gradient(_scrimBrush, center, new(Scale(210)),
                light ? 0xD8AEC9FCu : 0xCF455B7Bu, light ? 0xC7D8E6FFu : 0xBC1B2A42u,
                light ? 0xC7E8F0FEu : 0xB8101C30u, light ? 0xC7E8F0FEu : 0xB8101C30u);
        }

        bool show = progress > 0.02f && _lastCue != GroupDropCue.None;
        _badge.Visual.IsVisible = show;
        if (!show) return;
        var key = (_lastCue, dpi, light, incomingCount, totalCount, (int)width);
        if (_badgeKey != key || _badge.NeedsRedraw)
        {
            _badgeKey = key;
            string title = _lastCue == GroupDropCue.Add ? "松开以加入" : "松开以合并";
            string count = incomingCount <= 0 ? "" : _lastCue == GroupDropCue.Add
                ? $"+{incomingCount} 项" : $"+{incomingCount} 项 · 共 {totalCount} 项";
            int textWidth = Scale(78);
            int countWidth = count.Length == 0 ? 0 : Scale(count.Length * 7 + 15);
            int available = Math.Max(0, (int)width - Scale(8));
            if (Scale(40) + textWidth + countWidth > available) countWidth = 0;
            _badgeWidth = Math.Min(available, Scale(40) + textWidth + countWidth);
            _badgeHeight = Scale(40);
            if (_badgeWidth <= 0)
            {
                _badge.Visual.IsVisible = false;
                return;
            }

            uint foreground = light ? 0xFFFFFFFFu : 0xFF041E49u;
            int glyphSize = Scale(10);
            var glyph = new Win32.Rect(1, 1, glyphSize, glyphSize);
            _badgeBackGlyph.Draw(glyphSize + 2, glyphSize + 2,
                ink => ink.Stroke(glyph, Scale(2), 1.25f, foreground));
            _badgeFrontGlyph.Draw(glyphSize + 2, glyphSize + 2,
                ink => ink.Fill(glyph, foreground, Scale(2)));
            _badge.Draw(_badgeWidth, _badgeHeight, ink =>
            {
                ink.Fill(new(0, 0, _badgeWidth, _badgeHeight), light ? 0xFF0B57D0u : 0xFFD3E3FDu, _badgeHeight / 2f);
                ink.DrawText(title, new(Scale(32), 0, Math.Min(textWidth, _badgeWidth - Scale(32)), _badgeHeight),
                    Scale(14), 600, foreground, middle: true);
                if (countWidth <= 0) return;
                int chipX = _badgeWidth - countWidth - Scale(7);
                ink.Fill(new(chipX, Scale(8), countWidth, Scale(24)), light ? 0x38FFFFFFu : 0x1F041E49u, Scale(12));
                ink.DrawText(count, new(chipX, 0, countWidth, _badgeHeight),
                    Scale(12), 600, foreground, centered: true, middle: true);
            });
        }

        if (_badgeWidth <= 0) return;
        var badge = _badge.Visual;
        badge.Offset = new((width - _badgeWidth) / 2, (height - _badgeHeight) / 2, 0);
        badge.CenterPoint = new(_badgeWidth / 2f, _badgeHeight / 2f, 0);
        float badgeScale = 0.82f + 0.18f * progress;
        badge.Scale = new(badgeScale, badgeScale, 1);
        badge.Opacity = Math.Clamp(progress * 1.25f, 0, 1);
        float pulse = 0.5f - 0.5f * MathF.Cos((tickMs % 1600) / 1600f * 2f * MathF.PI);
        _badgeBackGlyph.Visual.Offset = new(Scale(11) + Scale(3) * pulse, Scale(11) + Scale(2) * pulse, 0);
        _badgeBackGlyph.Visual.Opacity = 0.9f + 0.1f * pulse;
        _badgeFrontGlyph.Visual.Offset = new(Scale(16) - Scale(3) * pulse, Scale(16) - Scale(2) * pulse, 0);
        _badgeFrontGlyph.Visual.Opacity = 0.58f + 0.36f * pulse;
    }

    public void SetRipple(float progress, float localX, float localY, float width, float height, bool light)
    {
        _ripple.IsVisible = progress is > 0f and < 1f;
        if (!_ripple.IsVisible) return;
        float radius = MathF.Max(width, height) * 0.325f * (0.12f + 3.1f * (1f - MathF.Pow(1f - progress, 3f)));
        Place(_ripple, 0, 0, width, height);
        _ripple.Opacity = 0.95f * (1f - progress);
        Gradient(_rippleBrush, new(localX, localY), new(radius),
            light ? 0x6B0B57D0u : 0x6BA8C7FAu, light ? 0x350B57D0u : 0x35A8C7FAu, 0x14000000u, 0);
    }

    private static bool IsVertical(GlowSide side) => side is GlowSide.Left or GlowSide.Right;

    private static void Place(Visual visual, float x, float y, float width, float height)
    {
        visual.Offset = new(x, y, 0);
        visual.Size = new(width, height);
    }

    private static void Gradient(CompositionRadialGradientBrush brush, Vector2 center, Vector2 radius,
        uint first, uint second, uint third, uint last)
    {
        brush.MappingMode = CompositionMappingMode.Absolute;
        brush.EllipseCenter = center;
        brush.EllipseRadius = radius;
        Stop(0, first, 0);
        Stop(1, second, 0.28f);
        Stop(2, third, 0.62f);
        Stop(3, last, 1);

        void Stop(int index, uint color, float offset)
        {
            var stop = brush.ColorStops[index];
            stop.Color = CompositionInk.ColorOf(color);
            stop.Offset = offset;
        }
    }

    private static void Glow(SpriteVisual target, CompositionRadialGradientBrush brush, float width, float height,
        GlowSide side, float along, float depth, float spread, float opacity)
    {
        bool vertical = IsVertical(side);
        along = Math.Clamp(along, 0, vertical ? height : width);
        Vector2 center = side switch
        {
            GlowSide.Left => new(0, along),
            GlowSide.Right => new(width, along),
            GlowSide.Top => new(along, 0),
            _ => new(along, height),
        };
        Place(target, 0, 0, width, height);
        target.Opacity = Math.Clamp(opacity, 0, 1);
        Gradient(brush, center, vertical ? new(depth, spread) : new(spread, depth),
            0xC8A8C7FAu, 0x668AB4F8u, 0x228AB4F8u, 0x008AB4F8u);
    }

    public void Dispose()
    {
        _surface.Surface.Children.Remove(_card);
        Header.Dispose();
        Content.Dispose();
        _ghost.Dispose();
        _badgeBackGlyph.Dispose();
        _badgeFrontGlyph.Dispose();
        _badge.Dispose();
        _body.Dispose();
        _header.Dispose();
        _horizontal.Dispose();
        _vertical.Dispose();
        _contact.Dispose();
        _scrim.Dispose();
        _ripple.Dispose();
        _halo.Dispose();
        _outline.Dispose();
        _card.Dispose();
        _clip.Dispose();
        _cardGeometry.Dispose();
        _haloShape.Dispose();
        _outlineShape.Dispose();
        _haloGeometry.Dispose();
        _outlineGeometry.Dispose();
        _bodyBrush.Dispose();
        _headerBrush.Dispose();
        _haloBrush.Dispose();
        _outlineBrush.Dispose();
        _horizontalBrush.Dispose();
        _verticalBrush.Dispose();
        _contactBrush.Dispose();
        _scrimBrush.Dispose();
        _rippleBrush.Dispose();
    }
}
