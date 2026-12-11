using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class GroupCompositionFrame : IDisposable
{
    private readonly DesktopSurfaceWindow _surface;
    private nint Window => _surface.Handle;
    private readonly Canvas _card = new() { RenderTransformOrigin = RelativePoint.TopLeft };
    private readonly Border _body = new(), _header = new(), _outline = new();
    private readonly Border _horizontal = new(), _vertical = new(), _contact = new();
    private readonly CompositionCanvas _badge = new();
    internal readonly CompositionCanvas Header = new();
    internal readonly CompositionCanvas Content = new() { RenderTransformOrigin = RelativePoint.TopLeft };
    private Win32.Rect _windowBounds, _windowRegion;
    private int _regionRadius = -1;
    private uint _border;
    private (GroupDropCue Cue, uint Dpi, int Width, int Height) _badgeState;

    public GroupCompositionFrame(DesktopSurfaceWindow surface)
    {
        _surface = surface;
        _card.Children.AddRange([_body, _header, _horizontal, _vertical, _contact, Content, Header, _outline, _badge]);
        surface.Surface.Children.Add(_card);
    }

    public static uint Argb(uint colorRef, int alpha = 255) =>
        (uint)alpha << 24 | (colorRef & 255) << 16 | (colorRef & 0xFF00) | (colorRef >> 16 & 255);

    public void Present(Win32.Rect canvas, float left, float top, float width, float height, float scale,
        int headerHeight, float progress, float radius, float inputRadius, float opacity, uint body, uint header, uint border)
    {
        Place(_card, left, top, width, height);
        _card.RenderTransform = new ScaleTransform(scale, scale);
        _card.Opacity = opacity;
        radius = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        _card.Clip = new RectangleGeometry(new Rect(0, 0, width, height)) { RadiusX = radius, RadiusY = radius };
        Place(_header, 0, 0, width, Math.Min(headerHeight, height));
        Place(_body, 0, headerHeight, width, Math.Max(0, height - headerHeight));
        _header.Background = CompositionInk.Brush(header);
        _body.Background = CompositionInk.Brush(body);
        float contentScale = 0.94f + 0.06f * progress;
        Canvas.SetLeft(Content, width * (1 - contentScale) / 2);
        Canvas.SetTop(Content, headerHeight);
        Content.RenderTransform = new ScaleTransform(contentScale, contentScale);
        Content.Opacity = progress;
        float inset = 1.5f / scale;
        Place(_outline, inset, inset, Math.Max(0, width - 2 * inset), Math.Max(0, height - 2 * inset));
        _outline.CornerRadius = new CornerRadius(Math.Max(0, radius - inset));
        _outline.BorderThickness = new Thickness(1 / scale);
        _border = border;

        if (!_windowBounds.Equals(canvas))
        {
            const uint noZOrderOrActivate = 0x0014;
            if (Win32.SetWindowPos(Window, 0, canvas.Left, canvas.Top, canvas.Width, canvas.Height, noZOrderOrActivate) == 0)
                throw new Win32Exception("无法更新分组窗口位置。");
            _windowBounds = canvas;
        }

        int x = (int)MathF.Floor(left), y = (int)MathF.Floor(top);
        var region = new Win32.Rect(x, y, (int)MathF.Ceiling(left + width * scale) - x,
            (int)MathF.Ceiling(top + height * scale) - y);
        int corner = (int)MathF.Round(Math.Min(inputRadius, Math.Min(width, height) / 2) * scale);
        if (_windowRegion.Equals(region) && _regionRadius == corner) return;
        nint handle = corner == 0 ? Win32.CreateRectRgn(region.Left, region.Top, region.Right, region.Bottom)
            : Win32.CreateRoundRectRgn(region.Left, region.Top, region.Right + 1, region.Bottom + 1, 2 * corner, 2 * corner);
        if (handle == 0) throw new Win32Exception("无法创建分组命中区域。");
        if (Win32.SetWindowRgn(Window, handle, 1) == 0)
        {
            Win32.DeleteObject(handle);
            throw new Win32Exception("无法应用分组命中区域。");
        }
        (_windowRegion, _regionRadius) = (region, corner);
    }

    public void SetSnapGlow(EdgeGlow? horizontal, EdgeGlow? vertical, float x, float y, float width, float height,
        float scale, int depth)
    {
        Draw(_horizontal, horizontal);
        Draw(_vertical, vertical);

        void Draw(Border target, EdgeGlow? glow)
        {
            target.IsVisible = glow.HasValue;
            if (glow is not { } edge) return;
            float origin = IsVertical(edge.Side) ? y : x;
            float along = (edge.Start + (edge.End - edge.Start) / 2f - origin) / scale;
            Glow(target, width, height, edge.Side, along, depth,
                Math.Max(depth, (edge.End - edge.Start) / scale * 0.65f), edge.Intensity * 0.006f);
        }
    }

    public void SetDropFeedback(GroupDropCue cue, GroupContact? contact, float x, float y,
        float width, float height, float scale, uint dpi)
    {
        _contact.IsVisible = contact.HasValue;
        _outline.BorderBrush = CompositionInk.Brush(cue == GroupDropCue.None ? _border : 0xE6E4F3FF);
        int Scale(int value) => LayoutScale.ToPixels(value, dpi);
        if (contact is { } edge)
        {
            float origin = IsVertical(edge.Side) ? y : x;
            Glow(_contact, width, height, edge.Side, (edge.Position - origin) / scale,
                Scale(cue == GroupDropCue.None ? 31 : 82), Scale(cue == GroupDropCue.None ? 76 : 116),
                cue == GroupDropCue.None ? 0.42f : 0.9f);
        }

        _badge.IsVisible = cue != GroupDropCue.None;
        if (cue == GroupDropCue.None) return;
        int badgeWidth = Math.Min(Scale(148), (int)width - Scale(8));
        int badgeHeight = Math.Min(Scale(38), (int)height - Scale(4));
        if (badgeWidth <= Scale(32) || badgeHeight <= Scale(16))
        {
            _badge.IsVisible = false;
            return;
        }
        var state = (cue, dpi, badgeWidth, badgeHeight);
        if (_badgeState != state || _badge.NeedsRedraw)
        {
            _badge.Draw(badgeWidth, badgeHeight, ink =>
            {
                int pillHeight = badgeHeight - Scale(3);
                var pill = new Win32.Rect(0, 0, badgeWidth, pillHeight);
                float radius = pillHeight / 2f;
                ink.Fill(new Win32.Rect(Scale(2), Scale(3), badgeWidth - Scale(4), pillHeight), 0x44091120, radius);
                ink.Fill(pill, 0x555C758B, radius);
                ink.Fill(pill, 0x20FFFFFF, radius);
                ink.Stroke(pill, radius - 0.5f, 1, 0x89E2F2FF);
                string label = cue == GroupDropCue.Merge ? "松开以合并" : "松开以加入";
                int glyphLeft = Math.Max(Scale(8), (badgeWidth - Scale(105)) / 2);
                int glyphTop = (pillHeight - Scale(16)) / 2;
                const uint glyph = 0xFFF5FAFF;
                ink.Stroke(new(glyphLeft, glyphTop, Scale(11), Scale(9)), Scale(2), 1, glyph);
                ink.Stroke(new(glyphLeft + Scale(6), glyphTop + Scale(6), Scale(11), Scale(10)), Scale(2), 1, glyph);
                ink.Line(new(glyphLeft + Scale(4), glyphTop + Scale(7)), new(glyphLeft + Scale(10), glyphTop + Scale(7)), 1, glyph);
                ink.Line(new(glyphLeft + Scale(8), glyphTop + Scale(5)), new(glyphLeft + Scale(10), glyphTop + Scale(7)), 1, glyph);
                ink.Line(new(glyphLeft + Scale(10), glyphTop + Scale(7)), new(glyphLeft + Scale(8), glyphTop + Scale(9)), 1, glyph);
                int labelLeft = glyphLeft + Scale(23);
                ink.DrawText(label, new(labelLeft, 0, badgeWidth - labelLeft - Scale(6), pillHeight),
                    Scale(14), 600, glyph, middle: true);
            });
            _badgeState = state;
        }
        Place(_badge, MathF.Round((width - badgeWidth) / 2), MathF.Round((height - badgeHeight) / 2), badgeWidth, badgeHeight);
    }

    private static bool IsVertical(GlowSide side) => side is GlowSide.Left or GlowSide.Right;

    private static void Place(Control control, double x, double y, double width, double height)
    {
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        control.Width = width;
        control.Height = height;
    }

    private static void Glow(Border target, float width, float height, GlowSide side, float along,
        float depth, float spread, float opacity)
    {
        bool vertical = IsVertical(side);
        along = Math.Clamp(along, 0, vertical ? height : width);
        var point = side switch
        {
            GlowSide.Left => new Point(0, along),
            GlowSide.Right => new Point(width, along),
            GlowSide.Top => new Point(along, 0),
            _ => new Point(along, height),
        };
        var center = new RelativePoint(point, RelativeUnit.Absolute);
        target.Width = width;
        target.Height = height;
        target.Opacity = Math.Clamp(opacity, 0, 1);
        target.Background = new RadialGradientBrush
        {
            Center = center,
            GradientOrigin = center,
            RadiusX = new RelativeScalar(vertical ? depth : spread, RelativeUnit.Absolute),
            RadiusY = new RelativeScalar(vertical ? spread : depth, RelativeUnit.Absolute),
            GradientStops = new GradientStops
            {
                new(Color.FromUInt32(0xD2D9EFFF), 0),
                new(Color.FromUInt32(0x759ABBF5), 0.24),
                new(Color.FromUInt32(0x34888FD4), 0.55),
                new(Color.FromUInt32(0x00257494), 1),
            },
        };
    }

    public void Dispose()
    {
        _surface.Surface.Children.Remove(_card);
        Header.Dispose();
        Content.Dispose();
        _badge.Dispose();
    }
}
