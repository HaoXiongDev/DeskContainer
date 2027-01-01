using System.ComponentModel;
using System.Numerics;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Composition;
using Windows.UI.ViewManagement;

namespace DeskContainer.App;

internal sealed class GroupCompositionFrame : IDisposable
{
    private readonly DesktopSurfaceWindow _surface;
    private readonly ContainerVisual _card, _snapLight, _dropLight;
    private bool _breathing;
    private readonly CompositionRoundedRectangleGeometry _cardGeometry;
    private readonly CompositionGeometricClip _clip;
    private readonly SpriteVisual _body, _header, _horizontal, _vertical, _contact, _scrim;
    private readonly CompositionRadialGradientBrush _horizontalBrush, _verticalBrush, _contactBrush;
    private readonly SpriteVisual _horizontalLine, _verticalLine;
    private readonly CompositionRadialGradientBrush _horizontalLineBrush, _verticalLineBrush;
    private readonly CompositionColorBrush _scrimBrush;
    private readonly ShapeVisual _halo, _outline;
    private readonly CompositionSpriteShape _haloShape, _outlineShape;
    private readonly CompositionRoundedRectangleGeometry _haloGeometry, _outlineGeometry;
    private readonly CompositionColorBrush _bodyBrush, _headerBrush, _haloBrush, _outlineBrush;
    private readonly CompositionCanvas _ghost = new(), _badge = new();
    private readonly CompositionCanvas _badgeBackGlyph = new(), _badgeFrontGlyph = new();
    internal readonly CompositionCanvas Header = new();
    internal CompositionCanvas Content { get; private set; } = new();
    private readonly ContainerVisual _pages;
    private readonly List<(CompositionCanvas Page, float X, float Alpha)> _outgoing = [];
    private float _tabDistance;
    private readonly UISettings _settings = new();
    private uint _lightAccent, _darkAccent;

    public uint Accent(bool light) => light ? _lightAccent : _darkAccent;

    public void RefreshAccent()
    {
        _lightAccent = Read(UIColorType.AccentDark1);
        _darkAccent = Read(UIColorType.AccentLight2);

        uint Read(UIColorType type)
        {
            var color = _settings.GetColorValue(type);
            return 0xFF000000u | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
        }
    }

    public void BeginTabTransition(int distance)
    {
        _tabDistance = distance;
        for (int i = _outgoing.Count - 1; i >= 0; i--)
        {
            var page = _outgoing[i].Page;
            if (page.Visual.Opacity < 0.01f)
            {
                page.Dispose();
                _outgoing.RemoveAt(i);
            }
            else _outgoing[i] = (page, page.Visual.Offset.X, page.Visual.Opacity);
        }
        _outgoing.Add((Content, Content.Visual.Offset.X, Content.Visual.Opacity));
        Content = new();
        Content.Attach(_pages);
    }

    internal Vector3 ContentOffset { get; private set; }
    private Win32.Rect _windowBounds, _windowRegion, _pendingRegion, _lastCardScreenBounds;
    private LayeredSnapshotWindow? _handoff;
    private bool _handoffActive, _disposed;
    private int _handoffGeneration;
    private uint _border, _lastBody, _lastHeader;
    private int _lastHeaderHeight;
    private float _radius, _lastRadius, _lastOutlineThickness, _lastOpacity = 1f;
    private float _lastHeaderOpacity = 1f, _lastPagesOpacity = 1f, _lastContentOpacity = 1f;
    private Vector3 _lastContentOffset;
    private bool _ghostDirty = true;
    private (bool Light, uint Dpi, string Title, int Count, string? M0, string? M1, string? M2) _ghostKey;
    private (GroupDropCue Cue, uint Dpi, bool Light, int Incoming, int Total, int Width, int Height) _badgeKey;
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
        _snapLight = compositor.CreateContainerVisual();
        (_horizontal, _horizontalBrush) = Gradient(_snapLight);
        (_vertical, _verticalBrush) = Gradient(_snapLight);
        RefreshAccent();
        _pages = compositor.CreateContainerVisual();
        _card.Children.InsertAtTop(_pages);
        Content.Attach(_pages);
        Header.Attach(_card);
        _scrimBrush = compositor.CreateColorBrush();
        _scrim = Sprite(_scrimBrush);
        _ghost.Attach(_card);
        _dropLight = compositor.CreateContainerVisual();
        _card.Children.InsertAtTop(_dropLight);
        (_contact, _contactBrush) = Gradient(_dropLight);
        (_halo, _haloGeometry, _haloShape) = Outline(_haloBrush, _dropLight);
        (_outline, _outlineGeometry, _outlineShape) = Outline(_outlineBrush, _card);
        _card.Children.InsertAtTop(_snapLight);
        (_horizontalLine, _horizontalLineBrush) = Gradient(_snapLight);
        (_verticalLine, _verticalLineBrush) = Gradient(_snapLight);
        _badge.Attach(_card);
        _badgeBackGlyph.Attach(_badge.Visual);
        _badgeFrontGlyph.Attach(_badge.Visual);
        surface.Surface.Children.InsertAtTop(_card);

        SpriteVisual Sprite(CompositionBrush brush, ContainerVisual? parent = null)
        {
            var sprite = compositor.CreateSpriteVisual();
            sprite.Brush = brush;
            (parent ?? _card).Children.InsertAtTop(sprite);
            return sprite;
        }

        (SpriteVisual, CompositionRadialGradientBrush) Gradient(ContainerVisual parent)
        {
            var brush = compositor.CreateRadialGradientBrush();
            for (int i = 0; i < 4; i++) brush.ColorStops.Add(compositor.CreateColorGradientStop());
            var sprite = Sprite(brush, parent);
            sprite.IsVisible = false;
            return (sprite, brush);
        }

        (ShapeVisual, CompositionRoundedRectangleGeometry, CompositionSpriteShape) Outline(CompositionColorBrush brush, ContainerVisual parent)
        {
            var geometry = compositor.CreateRoundedRectangleGeometry();
            var shape = compositor.CreateSpriteShape(geometry);
            shape.StrokeBrush = brush;
            var visual = compositor.CreateShapeVisual();
            visual.Shapes.Add(shape);
            parent.Children.InsertAtTop(visual);
            return (visual, geometry, shape);
        }
    }

    public static uint Argb(uint colorRef, int alpha = 255) =>
        (uint)alpha << 24 | (colorRef & 255) << 16 | (colorRef & 0xFF00) | (colorRef >> 16 & 255);

    public void Present(Win32.Rect canvas, float left, float top, float width, float height,
        int headerHeight, float progress, float radius, float opacity, uint body, uint header, uint border,
        float ghostProgress, float tabProgress,
        float outlineThickness,
        float regionLeft, float regionTop, float regionWidth, float regionHeight,
        bool synchronizeOrigin = false)
    {
        if (ghostProgress <= 0.001f)
        {
            left = MathF.Round(left);
            top = MathF.Round(top);
        }

        bool originChanged = canvas.Left != _windowBounds.Left || canvas.Top != _windowBounds.Top;
        if (synchronizeOrigin && originChanged && !_handoffActive &&
            _windowBounds.Width > 0 && _windowBounds.Height > 0 && Win32.IsWindowVisible(_surface.Handle) != 0)
        {
            BeginOriginHandoff();
        }

        Place(_card, left, top, width, height);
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
        _header.Opacity = contentFade;
        _body.Opacity = contentFade;
        Header.Visual.Opacity = _header.Opacity;

        _pages.Size = new(width, bodyHeight);
        _pages.Opacity = contentFade * Math.Min(1, progress * 2);
        ContentOffset = new(_tabDistance * (1 - tabProgress), headerHeight, 0);
        Content.Visual.Offset = ContentOffset;
        Content.Visual.Opacity = tabProgress;
        foreach (var (page, x, alpha) in _outgoing)
        {
            if (tabProgress >= 1) page.Dispose();
            else
            {
                page.Visual.Offset = new(x - _tabDistance * tabProgress, headerHeight, 0);
                page.Visual.Opacity = alpha * (1 - tabProgress);
            }
        }
        if (tabProgress >= 1) _outgoing.Clear();

        _border = border;
        UpdateOutline(_outline, _outlineGeometry, _outlineShape, width, height, outlineThickness);

        UpdateWindow(canvas, regionLeft, regionTop, regionWidth, regionHeight, originChanged);

        int cardLeft = (int)MathF.Floor(left);
        int cardTop = (int)MathF.Floor(top);
        _lastCardScreenBounds = new(canvas.Left + cardLeft, canvas.Top + cardTop,
            Math.Max(1, (int)MathF.Ceiling(left + width) - cardLeft),
            Math.Max(1, (int)MathF.Ceiling(top + height) - cardTop));
        _lastHeaderHeight = headerHeight;
        _lastRadius = _radius;
        _lastBody = body;
        _lastHeader = header;
        _lastOutlineThickness = outlineThickness;
        _lastOpacity = opacity;
        _lastHeaderOpacity = Header.Visual.Opacity;
        _lastPagesOpacity = _pages.Opacity;
        _lastContentOpacity = Content.Visual.Opacity;
        _lastContentOffset = ContentOffset;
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

    public void InvalidateWindowGeometry()
    {
        _windowBounds = default;
        _windowRegion = default;
        _pendingRegion = default;
        _handoffGeneration++;
        _handoffActive = false;
        _handoff?.Hide();
    }

    private void BeginOriginHandoff()
    {
        var bounds = _lastCardScreenBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        byte[] pixels = RenderCardSnapshot(bounds.Width, bounds.Height);
        byte alpha = (byte)Math.Clamp((int)MathF.Round(_lastOpacity * 255f), 0, 255);
        _handoff ??= new LayeredSnapshotWindow(AppLog.WindowProcedureFailed);
        if (!_handoff.Show(_surface.Handle, bounds, pixels, alpha)) return;
        _handoffActive = true;
        ClearRegion();
    }

    private byte[] RenderCardSnapshot(int width, int height)
    {
        var outlineColor = _outlineBrush.Color;
        uint outline = (uint)outlineColor.A << 24 | (uint)outlineColor.R << 16 |
            (uint)outlineColor.G << 8 | outlineColor.B;
        float thickness = _lastOutlineThickness;
        float inset = thickness / 2f;
        int headerHeight = Math.Min(_lastHeaderHeight, height);
        float pagesAlpha = _lastPagesOpacity * _lastContentOpacity;
        return CompositionInk.RenderPixels(width, height, ink =>
        {
            ink.DrawRoundedClipped(new(0, 0, width, height), _lastRadius, () =>
            {
                ink.Fill(new(0, 0, width, headerHeight), _lastHeader);
                if (height > headerHeight)
                    ink.Fill(new(0, headerHeight, width, height - headerHeight), _lastBody);
                Content.DrawOnto(ink, _lastContentOffset.X, _lastContentOffset.Y, pagesAlpha);
                Header.DrawOnto(ink, 0, 0, _lastHeaderOpacity);
                ink.Stroke(inset, inset, Math.Max(0, width - thickness), Math.Max(0, height - thickness),
                    Math.Max(0, _lastRadius - inset), thickness, outline);
            });
        });
    }

    private void ScheduleHandoffCompletion(int generation)
    {
        var render = _surface.WhenRendered();
        _ = render.ContinueWith(completed =>
        {
            if (completed.Exception is { } error)
                AppLog.WindowProcedureFailed(error.GetBaseException());
            if (!_surface.Dispatcher.TryEnqueue(() => FinishHandoff(generation)))
                AppLog.Write("WARN", "无法在 UI 线程完成分组窗口缩放切换。");
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void FinishHandoff(int generation)
    {
        if (_disposed || !_handoffActive || generation != _handoffGeneration) return;
        if (_pendingRegion.Width > 0 && _pendingRegion.Height > 0) ApplyRegion(_pendingRegion);
        _handoff?.Hide();
        _handoffActive = false;
    }

    private void ClearRegion()
    {
        nint handle = Win32.CreateRectRgn(0, 0, 0, 0);
        if (handle == 0) return;
        if (Win32.SetWindowRgn(_surface.Handle, handle, 1) == 0)
        {
            Win32.DeleteObject(handle);
            return;
        }
        _windowRegion = default;
    }

    private void ApplyRegion(Win32.Rect region)
    {
        nint handle = Win32.CreateRectRgn(region.Left, region.Top, region.Right, region.Bottom);
        if (handle == 0) throw new Win32Exception("无法创建分组窗口区域。");
        if (Win32.SetWindowRgn(_surface.Handle, handle, 1) == 0)
        {
            Win32.DeleteObject(handle);
            throw new Win32Exception("无法应用分组窗口区域。");
        }
        _windowRegion = region;
    }

    private void UpdateWindow(Win32.Rect canvas, float left, float top, float width, float height, bool originChanged)
    {
        if (!_windowBounds.Equals(canvas))
        {
            _surface.EnsureCompositionSize(canvas.Width, canvas.Height);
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
        if (_handoffActive)
        {
            _pendingRegion = region;
            if (originChanged) ScheduleHandoffCompletion(++_handoffGeneration);
            return;
        }
        if (_windowRegion.Equals(region)) return;
        ApplyRegion(region);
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

    // Pulse the light layers independently of drag geometry, so moving the pointer
    // never restarts the cycle or forces the icon surfaces to redraw at rest.
    public void SetBreathing(bool enabled)
    {
        if (_breathing == enabled) return;
        _breathing = enabled;
        if (!enabled)
        {
            _snapLight.StopAnimation(nameof(Visual.Opacity));
            _dropLight.StopAnimation(nameof(Visual.Opacity));
            _snapLight.Opacity = _dropLight.Opacity = 1;
            return;
        }

        var compositor = _card.Compositor;
        using var ease = compositor.CreateCubicBezierEasingFunction(new(0.42f, 0), new(0.58f, 1));
        using var pulse = compositor.CreateScalarKeyFrameAnimation();
        pulse.Duration = TimeSpan.FromMilliseconds(1600);
        pulse.IterationBehavior = AnimationIterationBehavior.Forever;
        pulse.InsertKeyFrame(0, 1);
        pulse.InsertKeyFrame(0.5f, 0.48f, ease);
        pulse.InsertKeyFrame(1, 1, ease);
        _snapLight.StartAnimation(nameof(Visual.Opacity), pulse);
        _dropLight.StartAnimation(nameof(Visual.Opacity), pulse);
    }

    public void SetSnapGlow(EdgeGlow? horizontal, EdgeGlow? vertical, float x, float y, float width, float height,
        uint dpi, bool light)
    {
        _snapLight.Size = _dropLight.Size = new(width, height);
        float thickness = LayoutScale.ToPixels(3, dpi);
        float depth = LayoutScale.ToPixels(30, dpi);
        Draw(_horizontal, _horizontalBrush, _horizontalLine, _horizontalLineBrush, horizontal);
        Draw(_vertical, _verticalBrush, _verticalLine, _verticalLineBrush, vertical);

        void Draw(SpriteVisual bloom, CompositionRadialGradientBrush bloomBrush,
            SpriteVisual line, CompositionRadialGradientBrush lineBrush, EdgeGlow? glow)
        {
            bloom.IsVisible = line.IsVisible = glow.HasValue;
            if (glow is not { } edge) return;
            bool upright = IsVertical(edge.Side);
            float start = edge.Start - (upright ? y : x);
            float length = edge.End - edge.Start;
            float half = length * 0.5f;
            float strength = edge.Intensity / 100f;
            Glow(bloom, bloomBrush, width, height, edge.Side, start + half, depth,
                half, strength * 0.32f);

            // Keep the luminous core on the shared edge, above the ordinary one-pixel outline.
            float left = upright ? (edge.Side == GlowSide.Left ? 0 : width - thickness) : start;
            float top = upright ? start : (edge.Side == GlowSide.Top ? 0 : height - thickness);
            Place(line, left, top, upright ? thickness : length, upright ? length : thickness);
            line.Opacity = strength;
            Vector2 radius = upright ? new(thickness * 4, half) : new(half, thickness * 4);
            if (light)
                Gradient(lineBrush, line.Size / 2, radius, 0xFF0078D4, 0xDB0086D9, 0x74008BD9, 0x00008BD9);
            else
                Gradient(lineBrush, line.Size / 2, radius, 0xFF75D9FF, 0xE65CCBFF, 0x7752C3FA, 0x0052C3FA);
        }
    }

    public void SetDropFeedback(GroupDropCue cue, GroupContact? contact, float x, float y,
        float width, float height, uint dpi, float progress, float lift,
        int incomingCount, int totalCount, bool light)
    {
        if (cue != GroupDropCue.None) _lastCue = cue;
        // Keep the quieter add style through fade-out, even after the pointer leaves.
        bool adding = _lastCue == GroupDropCue.Add;
        _contact.IsVisible = !adding && contact.HasValue;
        uint accent = Accent(light);
        var border = Vector4.Lerp(ToVector(_border), ToVector(accent), adding ? 0.65f * progress : progress);
        _outlineBrush.Color = global::Windows.UI.Color.FromArgb((byte)border.W, (byte)border.X, (byte)border.Y, (byte)border.Z);
        static Vector4 ToVector(uint color) => new(color >> 16 & 255, color >> 8 & 255, color & 255, color >> 24);
        int Scale(int size) => LayoutScale.ToPixels(size, dpi);
        float haloOpacity = (adding ? 0.08f : 0.34f) * progress + 0.14f * lift;
        _halo.IsVisible = haloOpacity > 0.01f;
        if (_halo.IsVisible)
        {
            _halo.Opacity = haloOpacity;
            _haloBrush.Color = CompositionInk.ColorOf(accent);
            float thickness = Scale(4) + (adding ? 0 : Scale(3) * progress);
            UpdateOutline(_halo, _haloGeometry, _haloShape, width, height, thickness);
        }
        if (!adding && contact is { } edge)
        {
            float origin = IsVertical(edge.Side) ? y : x;
            Glow(_contact, _contactBrush, width, height, edge.Side, (edge.Position - origin),
                Scale(28), Scale(112), 0.76f * progress);
        }

        _scrim.IsVisible = progress > 0.01f;
        if (_scrim.IsVisible)
        {
            Place(_scrim, 0, 0, width, height);
            _scrim.Opacity = (adding ? 0.025f : 0.06f) * progress;
            _scrimBrush.Color = CompositionInk.ColorOf(accent);
        }

        bool show = progress > 0.02f && _lastCue != GroupDropCue.None;
        _badge.Visual.IsVisible = show;
        if (!show) return;
        int badgeHeight = Math.Clamp((int)height - Scale(12), Scale(20), Scale(40));
        var key = (_lastCue, dpi, light, incomingCount, totalCount, (int)width, badgeHeight);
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
            _badgeHeight = badgeHeight;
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
            int chipHeight = Math.Min(Scale(24), _badgeHeight - Scale(8));
            _badge.Draw(_badgeWidth, _badgeHeight, ink =>
            {
                ink.Fill(new(0, 0, _badgeWidth, _badgeHeight), light ? 0xFF0B57D0u : 0xFFD3E3FDu, _badgeHeight / 2f);
                ink.DrawText(title, new(Scale(32), 0, Math.Min(textWidth, _badgeWidth - Scale(32)), _badgeHeight),
                    Scale(14), 600, foreground, middle: true);
                if (countWidth <= 0) return;
                int chipX = _badgeWidth - countWidth - Scale(7);
                ink.Fill(new(chipX, (_badgeHeight - chipHeight) / 2, countWidth, chipHeight),
                    light ? 0x38FFFFFFu : 0x1F041E49u, chipHeight / 2f);
                ink.DrawText(count, new(chipX, 0, countWidth, _badgeHeight),
                    Scale(12), 600, foreground, centered: true, middle: true);
            });
        }

        if (_badgeWidth <= 0) return;
        var badge = _badge.Visual;
        badge.Offset = new((width - _badgeWidth) / 2, (height - _badgeHeight) / 2 + Scale(4) * (1 - progress), 0);
        badge.Opacity = progress;
        int glyphTop = (_badgeHeight - Scale(17)) / 2;
        _badgeBackGlyph.Visual.Offset = new(Scale(11), glyphTop, 0);
        _badgeFrontGlyph.Visual.Offset = new(Scale(16), glyphTop + Scale(5), 0);
        _badgeFrontGlyph.Visual.Opacity = 0.78f;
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
            0xFFE1F5FFu, 0xB06FC9FFu, 0x443C9CFFu, 0x003C9CFFu);
    }

    public void Dispose()
    {
        _disposed = true;
        _handoffGeneration++;
        _handoffActive = false;
        _handoff?.Dispose();
        _handoff = null;
        SetBreathing(false);
        _surface.Surface.Children.Remove(_card);
        Header.Dispose();
        Content.Dispose();
        foreach (var entry in _outgoing) entry.Page.Dispose();
        _pages.Dispose();
        _ghost.Dispose();
        _badgeBackGlyph.Dispose();
        _badgeFrontGlyph.Dispose();
        _badge.Dispose();
        _body.Dispose();
        _header.Dispose();
        _horizontalLine.Dispose();
        _verticalLine.Dispose();
        _horizontalLineBrush.Dispose();
        _verticalLineBrush.Dispose();
        _horizontal.Dispose();
        _vertical.Dispose();
        _contact.Dispose();
        _scrim.Dispose();
        _halo.Dispose();
        _outline.Dispose();
        _snapLight.Dispose();
        _dropLight.Dispose();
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
    }
}
