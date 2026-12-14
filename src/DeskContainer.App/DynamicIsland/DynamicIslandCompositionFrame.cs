using System.Numerics;
using DeskContainer.Core.DynamicIsland;
using DeskContainer.Windows;
using DeskContainer.Windows.DynamicIsland;
using Microsoft.UI.Composition;

namespace DeskContainer.App.DynamicIsland;

internal enum IslandHitKind
{
    Decoration,
    ShellBody,
    ActionButton,
}

internal readonly record struct IslandHitRegion(
    Win32.Rect BoundsPx,
    IslandHitKind Kind,
    string? TargetId);

internal sealed class DynamicIslandCompositionFrame : IDisposable
{
    public const int ShadowMarginDip = 28;
    private const float CompactRadiusDip = 19f;
    private const float ExpandedRadiusDip = 14f;
    private const float PressedScale = 0.955f;
    private const float HiddenOffsetYDip = -64f;
    private const float HiddenScale = 0.86f;
    private const float GhostOpacity = 0.22f;

    private readonly IslandSurfaceHost _host;
    private readonly ContainerVisual _shellPivot;
    private readonly SpriteVisual _shadowVisual;
    private readonly DropShadow _dropShadow;
    private readonly ContainerVisual _shellClipContainer;
    private readonly CompositionRoundedRectangleGeometry _shellGeometry;
    private readonly CompositionGeometricClip _shellClip;
    private bool _showGlass;
    private readonly bool _acrylic;
    private readonly SpriteVisual _surfaceFillVisual;
    private readonly CompositionColorBrush _surfaceFillBrush;
    private readonly CompositionCanvas _noiseOverlay = new();
    private readonly CompositionCanvas _contentCanvas = new();
    private readonly ShapeVisual _outerBorderVisual;
    private readonly CompositionRoundedRectangleGeometry _outerBorderGeometry;
    private readonly CompositionSpriteShape _outerBorderShape;
    private readonly CompositionColorBrush _outerBorderBrush;

    private readonly List<IslandHitRegion> _hitRegions = [];

    private readonly IslandMediaPreview _media;
    private bool _reduced;
    private bool _viewVisible = true;
    private bool _pressed;
    private bool _viewCompact = true;
    private bool _viewWasMedia;
    private bool _wasVisible = true;
    private bool _springActive;
    public int CornerRadius { get; private set; }
    private IslandSpring _radius = new(CompactRadiusDip, 0.38f, 0.78f, 0.05f);
    private IslandSpring _widthDip = new(IslandMediaPreview.CompactWidth, 0.42f, 0.74f, 0.08f);
    private IslandSpring _heightDip = new(IslandMediaPreview.CompactHeight, 0.42f, 0.74f, 0.08f);
    private IslandSpring _offsetXDip = new(0f, 0.35f, 0.76f, 0.05f);
    private IslandSpring _offsetYDip = new(0f, 0.38f, 0.72f, 0.05f);
    private IslandSpring _scaleX = new(1f, 0.30f, 0.64f, 0.0006f);
    private IslandSpring _scaleY = new(1f, 0.30f, 0.64f, 0.0006f);
    private IslandSpring _opacity = new(1f, 0.22f, 1f, 0.002f);
    // Matches the shell width/height spring so the content crossfade shares the
    // morph's timing family and inherits its velocity through interruptions.
    private IslandSpring _mix = new(0f, 0.42f, 0.74f, 0.001f);
    private IslandSpring _contentOpacity = new(1f, 0.24f, 1f, 0.002f);
    private IslandSpring _contentOffsetY = new(0f, 0.28f, 0.86f, 0.02f);

    private string _lastContentKey = "";
    private bool _noiseRendered;
    private Win32.Rect _inputBounds;
    private uint _dpi = 96;
    private IslandThemeTokens _tokens;
    private string? _hoveredHitId;
    private string? _pressedHitId;

    public bool IsAnimating => _springActive || !AllSpringsSettled();

    public DynamicIslandCompositionFrame(IslandSurfaceHost host, IslandThemeTokens initialTokens)
    {
        _host = host;
        _tokens = initialTokens;
        var compositor = host.Compositor;

        _shellPivot = compositor.CreateContainerVisual();
        host.Surface.Children.InsertAtTop(_shellPivot);

        _dropShadow = compositor.CreateDropShadow();
        _dropShadow.BlurRadius = 26f;
        _dropShadow.Offset = new Vector3(0, 8f, 0);
        _dropShadow.Opacity = 0.65f;
        _shadowVisual = compositor.CreateSpriteVisual();
        _shadowVisual.Shadow = _dropShadow;
        _shellPivot.Children.InsertAtTop(_shadowVisual);

        _shellClipContainer = compositor.CreateContainerVisual();
        _shellGeometry = compositor.CreateRoundedRectangleGeometry();
        _shellClip = compositor.CreateGeometricClip(_shellGeometry);
        _shellClipContainer.Clip = _shellClip;
        _shellPivot.Children.InsertAtTop(_shellClipContainer);

        try
        {
            _acrylic = host.CreateAcrylicBackdrop();
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", "灵动岛背景模糊不可用，已使用备用底色。", error);
        }

        _surfaceFillBrush = compositor.CreateColorBrush(CompositionInk.ColorOf(initialTokens.SurfaceTintArgb));
        _surfaceFillVisual = compositor.CreateSpriteVisual();
        _surfaceFillVisual.Brush = _surfaceFillBrush;
        _shellClipContainer.Children.InsertAtTop(_surfaceFillVisual);

        _noiseOverlay.Attach(_shellClipContainer);
        _noiseOverlay.Visual.Opacity = 0.025f;

        _media = new IslandMediaPreview(_shellClipContainer);
        _contentCanvas.Attach(_shellClipContainer);

        _outerBorderBrush = compositor.CreateColorBrush(CompositionInk.ColorOf(initialTokens.BorderArgb));
        _outerBorderGeometry = compositor.CreateRoundedRectangleGeometry();
        _outerBorderShape = compositor.CreateSpriteShape(_outerBorderGeometry);
        _outerBorderShape.StrokeBrush = _outerBorderBrush;
        _outerBorderVisual = compositor.CreateShapeVisual();
        _outerBorderVisual.Shapes.Add(_outerBorderShape);
        _shellClipContainer.Children.InsertAtTop(_outerBorderVisual);
        SetTheme(initialTokens);
    }

    public void SetTheme(IslandThemeTokens tokens)
    {
        _tokens = tokens;
        _showGlass = _acrylic && !tokens.HighContrast && !IslandWindowInterop.IsReducedTransparency();
        _surfaceFillBrush.Color = CompositionInk.ColorOf(_showGlass || tokens.HighContrast
            ? tokens.SurfaceTintArgb : tokens.SurfaceFallbackArgb | 0xFF000000);
        _outerBorderBrush.Color = CompositionInk.ColorOf(tokens.BorderArgb);
        _dropShadow.Color = CompositionInk.ColorOf(tokens.OuterShadowArgb);
    }

    public void SetInteractionHighlight(string? hoveredId, string? pressedId)
    {
        _hoveredHitId = hoveredId;
        _pressedHitId = pressedId;
    }

    public void RetargetState(
        IslandActiveView view,
        bool visible,
        bool ghostPass,
        bool reducedMotion)
    {
        _reduced = reducedMotion;
        _viewVisible = visible;
        _viewCompact = view.Kind == IslandRenderKind.MediaCompact;
        bool compact = view.Kind == IslandRenderKind.MediaCompact;
        bool media = compact || view.Kind == IslandRenderKind.MediaExpanded;
        if (media && !_viewWasMedia)
        {
            // Entering media from another card type: start from that card's content state
            // instead of inheriting an unrelated shell width.
            _mix.Snap(compact ? 0f : 1f);
        }
        _viewWasMedia = media;
        // Organic impulses belong to fresh transitions from rest.
        // Interrupting an in-flight morph only retargets, preserving velocity without a jump.
        bool geometryAtRest = _widthDip.IsSettled && _heightDip.IsSettled && _radius.IsSettled;

        if (visible && !_wasVisible && geometryAtRest)
        {
            ApplyAppleImpulse(vy: 110f, vsy: 0.18f);
        }
        _wasVisible = visible;

        var (targetWidth, targetHeight, targetRadius) = TargetGeometry(view);
        float previousWidth = _widthDip.Target;
        float previousHeight = _heightDip.Target;
        _widthDip.SetTarget(targetWidth);
        _heightDip.SetTarget(targetHeight);
        _radius.SetTarget(targetRadius);
        if (geometryAtRest &&
            (MathF.Abs(targetWidth - previousWidth) > 30f || MathF.Abs(targetHeight - previousHeight) > 25f))
        {
            bool expanding = targetWidth * targetHeight > previousWidth * previousHeight;
            ApplyAppleImpulse(
                vy: expanding ? 65f : -45f,
                vsx: expanding ? 0.16f : -0.10f,
                vsy: expanding ? 0.22f : -0.14f);
        }

        _offsetXDip.SetTarget(0f);
        _offsetYDip.SetTarget(!visible ? HiddenOffsetYDip : 0f);
        _opacity.SetTarget(!visible ? 0f : ghostPass ? GhostOpacity : 1f);
        UpdateScaleTargets();

        if (media)
        {
            _mix.SetTarget(compact ? 0f : 1f);
        }

        if (!string.Equals(_lastContentKey, view.ContentKey, StringComparison.Ordinal))
        {
            _lastContentKey = view.ContentKey;
            if (!media && visible && !reducedMotion)
            {
                _contentOpacity.Snap(0f);
                _contentOpacity.SetTarget(1f);
                _contentOffsetY.Snap(-4f);
                _contentOffsetY.SetTarget(0f);
            }
            else
            {
                _contentOpacity.Snap(1f);
                _contentOffsetY.Snap(0f);
            }
        }

        if (reducedMotion)
        {
            SnapSprings();
        }
    }

    public void SetPressed(bool pressed)
    {
        if (_pressed == pressed)
        {
            return;
        }

        _pressed = pressed;
        UpdateScaleTargets();
    }

    public void SnapHidden()
    {
        _wasVisible = false;
        _viewVisible = false;
        _viewCompact = false;
        _viewWasMedia = false;
        _pressed = false;
        _widthDip.Snap(IslandMediaPreview.CompactWidth);
        _heightDip.Snap(IslandMediaPreview.CompactHeight);
        _radius.Snap(CompactRadiusDip);
        _offsetXDip.Snap(0f);
        _offsetYDip.Snap(HiddenOffsetYDip);
        _scaleX.Snap(HiddenScale);
        _scaleY.Snap(HiddenScale);
        _opacity.Snap(0f);
        _mix.Snap(0f);
        _contentOpacity.Snap(1f);
        _contentOffsetY.Snap(0f);
        _springActive = false;
    }

    public Win32.Rect RenderFrame(
        float deltaSeconds,
        MonitorGeometry monitor,
        IslandActiveView view,
        bool visible)
    {
        _dpi = monitor.Dpi;
        _springActive = AdvanceSprings(deltaSeconds);
        float mix = Math.Clamp(_mix.Value, 0f, 1f);

        float pixelScale = _dpi / 96f;
        int Px(double dip) => (int)MathF.Round((float)(dip * pixelScale));

        float shellW = MathF.Max(1f, MathF.Max(120f, _widthDip.Value) * pixelScale);
        float shellH = MathF.Max(1f, MathF.Max(28f, _heightDip.Value) * pixelScale);
        float shellR = Math.Clamp(MathF.Max(0f, _radius.Value) * pixelScale, 0f, MathF.Min(shellW, shellH) / 2f);
        float opacity = Math.Clamp(_opacity.Value, 0f, 1f);
        float scaleX = MathF.Max(0.7f, _scaleX.Value);
        float scaleY = MathF.Max(0.7f, _scaleY.Value);
        int shadowPad = Px(ShadowMarginDip);

        bool shellVisible = opacity > 0.01f;
        bool anyVisualVisible = shellVisible || visible;

        int centerX = monitor.WorkArea.Left + monitor.WorkArea.Width / 2;
        int shellScreenLeft = (int)MathF.Round(centerX - shellW / 2f + _offsetXDip.Value * pixelScale);
        int shellScreenTop = monitor.WorkArea.Top +
            (int)MathF.Round((float)(IslandOcclusionStateMachine.DefaultTopMarginDip + _offsetYDip.Value) * pixelScale);

        // Keep the swap chain stationary while the centered shell morphs.
        int canvasW = Math.Max(Px(448), (int)MathF.Ceiling(shellW)) + shadowPad * 2;
        int canvasLeft = centerX - canvasW / 2;
        int canvasTop = monitor.WorkArea.Top;
        int canvasH = Math.Max(Px(200), shellScreenTop + (int)MathF.Ceiling(shellH) - canvasTop) + shadowPad;

        _host.SetVisualBounds(new Win32.Rect(canvasLeft, canvasTop, canvasW, canvasH), anyVisualVisible);

        float shellLeft = shellScreenLeft - canvasLeft;
        float shellTop = shellScreenTop - canvasTop;

        _shellPivot.Offset = new Vector3(shellLeft, shellTop, 0f);
        _shellPivot.Size = new Vector2(shellW, shellH);
        _shellPivot.CenterPoint = new Vector3(shellW / 2f, 0f, 0f);
        _shellPivot.Scale = new Vector3(scaleX, scaleY, 1f);
        _shellPivot.Opacity = opacity;
        _shellPivot.IsVisible = shellVisible;

        _shadowVisual.Size = new Vector2(shellW, shellH);
        _dropShadow.BlurRadius = 36f * pixelScale;
        _dropShadow.Offset = new Vector3(0f, 14f * pixelScale, 0f);
        _dropShadow.Opacity = _tokens.IsLight ? 0.24f : 0.46f;

        _shellClipContainer.Size = new Vector2(shellW, shellH);
        _shellGeometry.Size = new Vector2(shellW, shellH);
        _shellGeometry.CornerRadius = new Vector2(shellR);
        _surfaceFillVisual.Size = new Vector2(shellW, shellH);

        EnsureNoiseTexture(Px(120));
        _noiseOverlay.Visual.Scale = new Vector3(shellW / _noiseOverlay.Visual.Size.X, shellH / _noiseOverlay.Visual.Size.Y, 1);
        _noiseOverlay.Visual.IsVisible = !_tokens.HighContrast;

        const float stroke = 1f;
        _outerBorderVisual.Size = new Vector2(shellW, shellH);
        _outerBorderGeometry.Offset = new Vector2(stroke / 2f);
        _outerBorderGeometry.Size = new Vector2(MathF.Max(0, shellW - stroke), MathF.Max(0, shellH - stroke));
        _outerBorderGeometry.CornerRadius = new Vector2(MathF.Max(0, shellR - stroke / 2f));
        _outerBorderShape.StrokeThickness = stroke;

        int drawW = Math.Max(1, (int)MathF.Ceiling(shellW));
        int drawH = Math.Max(1, (int)MathF.Ceiling(shellH));
        _contentCanvas.Visual.Opacity = Math.Clamp(_contentOpacity.Value, 0f, 1f);
        _contentCanvas.Visual.Offset = new Vector3(0f, _contentOffsetY.Value * pixelScale, 0f);
        _contentCanvas.Visual.IsVisible = view.Expanded is not null;
        _hitRegions.Clear();
        if (view.Kind is IslandRenderKind.MediaCompact or IslandRenderKind.MediaExpanded)
        {
            _media.Render(new Vector2(shellW, shellH), _dpi, _tokens, _reduced, mix);
            _hitRegions.Add(new IslandHitRegion(new Win32.Rect(0, 0, drawW, drawH), IslandHitKind.ShellBody, null));
            if (view.Kind == IslandRenderKind.MediaExpanded && mix > 0.9f)
            {
                int left = (drawW - Px(IslandMediaPreview.ExpandedWidth)) / 2;
                int top = (drawH - Px(IslandMediaPreview.ExpandedHeight)) / 2;
                _hitRegions.Add(new(new(left + Px(19), top + Px(69), Px(380), Px(12)), IslandHitKind.Decoration, null));
                _hitRegions.Add(new(new(left + Px(190), top + Px(101), Px(112), Px(36)), IslandHitKind.Decoration, null));
            }
        }
        else if (view.Expanded is { } expanded)
        {
            _media.Hide();
            DrawNotificationFlyout(drawW, drawH, expanded, Px);
        }

        CornerRadius = (int)MathF.Round(shellR * MathF.Min(scaleX, scaleY));
        float scaleOffsetX = shellW * (1f - scaleX) / 2f;
        int scaledW = Math.Max(1, (int)MathF.Round(shellW * scaleX));
        int scaledH = Math.Max(1, (int)MathF.Round(shellH * scaleY));
        var backdropBounds = new Win32.Rect(
            (int)MathF.Round(shellLeft + scaleOffsetX),
            (int)MathF.Round(shellTop),
            scaledW,
            scaledH);
        _inputBounds = new Win32.Rect(
            (int)MathF.Round(shellScreenLeft + scaleOffsetX),
            shellScreenTop,
            scaledW,
            scaledH);
        _host.UpdateBackdrop(backdropBounds, CornerRadius, _showGlass && opacity > 0.8f);
        _host.CommitFrame();
        return _inputBounds;
    }

    public IslandHitRegion? HitTest(Win32.Point localPoint)
    {
        // Capture also delivers releases outside the rounded window.
        if (!IsInsideRoundedShell(localPoint.X, localPoint.Y)) return null;

        for (int i = _hitRegions.Count - 1; i >= 0; i--)
        {
            var r = _hitRegions[i].BoundsPx;
            if (localPoint.X >= r.Left && localPoint.X < r.Right &&
                localPoint.Y >= r.Top && localPoint.Y < r.Bottom)
            {
                return _hitRegions[i];
            }
        }

        return null;
    }

    private bool IsInsideRoundedShell(int x, int y)
    {
        int width = _inputBounds.Width;
        int height = _inputBounds.Height;
        if (x < 0 || x >= width || y < 0 || y >= height) return false;
        float radius = Math.Min(CornerRadius, Math.Min(width, height) / 2f);
        float dx = Math.Max(radius - Math.Min(x + 0.5f, width - x - 0.5f), 0);
        float dy = Math.Max(radius - Math.Min(y + 0.5f, height - y - 0.5f), 0);
        return dx * dx + dy * dy <= radius * radius;
    }

    public bool IsInsideTargetShell(MonitorGeometry monitor, IslandActiveView view, Win32.Point screenPoint)
    {
        var (widthDip, heightDip, _) = TargetGeometry(view);
        return IsInsideShell(monitor, widthDip, heightDip, screenPoint);
    }

    private static bool IsInsideShell(
        MonitorGeometry monitor,
        float widthDip,
        float heightDip,
        Win32.Point screenPoint)
    {
        float pixelScale = monitor.Dpi / 96f;
        float width = widthDip * pixelScale;
        float height = heightDip * pixelScale;
        float centerX = monitor.WorkArea.Left + monitor.WorkArea.Width / 2f;
        float left = centerX - width / 2f;
        float top = monitor.WorkArea.Top +
            (float)IslandOcclusionStateMachine.DefaultTopMarginDip * pixelScale;
        return screenPoint.X >= left && screenPoint.X < left + width &&
            screenPoint.Y >= top && screenPoint.Y < top + height;
    }

    private void EnsureNoiseTexture(int size)
    {
        if (_noiseRendered) return;
        _noiseRendered = true;
        int dim = Math.Clamp(size, 64, 160);
        _noiseOverlay.Draw(dim, dim, ink =>
        {
            var rng = new Random(2026);
            for (int i = 0; i < 420; i++)
            {
                int x = rng.Next(dim);
                int y = rng.Next(dim);
                ink.Fill(new Win32.Rect(x, y, 1, 1), rng.Next(2) == 0 ? 0xFFFFFFFFu : 0xFF000000u);
            }
        });
    }

    private void DrawNotificationFlyout(int w, int h, IslandExpandedPresentation model, Func<double, int> px)
    {
        _hitRegions.Clear();
        _hitRegions.Add(new IslandHitRegion(new Win32.Rect(0, 0, w, h), IslandHitKind.ShellBody, null));

        _contentCanvas.Draw(w, h, ink =>
        {
            int padX = px(14);
            int padY = px(12);
            int y = padY;
            int contentW = w - padX * 2;
            int headerLeft = padX;

            if (model.ShowAccentPill)
            {
                int pillW = Math.Max(2, px(3));
                int pillH = px(14);
                ink.Fill(new Win32.Rect(headerLeft, y + px(3), pillW, pillH), _tokens.AccentArgb, pillW / 2f);
                headerLeft += pillW + px(8);
            }

            if (model.Graphic is { Kind: not IslandGraphicKind.None } graphic)
            {
                int artSize = px(32);
                var artRect = new Win32.Rect(headerLeft, y, artSize, artSize);
                ink.Fill(artRect, _tokens.SubtleFillArgb, px(6));
                int iconSize = px(16);
                uint color = graphic.PrimaryArgb != 0 ? graphic.PrimaryArgb : _tokens.AccentArgb;
                ink.Fill(new Win32.Rect(artRect.Left + (artSize - iconSize) / 2, artRect.Top + (artSize - iconSize) / 2, iconSize, iconSize), color, px(3));

                int textX = headerLeft + artSize + px(10);
                int textW = Math.Max(1, w - padX - textX);
                string meta = string.IsNullOrEmpty(model.HeaderTimestamp) ? (model.HeaderAppName ?? "Windows 通知") : $"{model.HeaderAppName} · {model.HeaderTimestamp}";
                ink.DrawTextAligned(meta, new Win32.Rect(textX, y, textW, px(15)), px(10.5), 400, _tokens.TextTertiaryArgb);
                ink.DrawTextAligned(model.Title, new Win32.Rect(textX, y + px(16), textW, px(18)), px(13), 600, _tokens.TextPrimaryArgb);
                y += px(38);
            }
            else
            {
                ink.DrawTextAligned(model.Title, new Win32.Rect(headerLeft, y, Math.Max(1, w - padX - headerLeft), px(22)), px(13), 600, _tokens.TextPrimaryArgb);
                y += px(26);
            }

            if (!string.IsNullOrEmpty(model.BodyText))
            {
                int bodyH = model.BodyExpanded ? px(40) : px(20);
                ink.DrawTextAligned(model.BodyText, new Win32.Rect(padX, y, contentW, bodyH), px(12), 400, _tokens.TextSecondaryArgb, wrap: model.BodyExpanded, middle: false);
            }

            if (model.Actions is { Count: > 0 } actions)
            {
                int btnH = px(28);
                int btnY = h - padY - btnH;
                int rx = w - padX;
                for (int i = actions.Count - 1; i >= 0; i--)
                {
                    var btn = actions[i];
                    int btnW = Math.Max(px(56), CompositionInk.MeasureLabelWidth(btn.Label, new Win32.Rect(0, 0, px(180), btnH), px(12), 500) + px(22));
                    var rect = new Win32.Rect(rx - btnW, btnY, btnW, btnH);
                    DrawActionButton(ink, btn, rect, px);
                    rx -= btnW + px(6);
                }

                if (!string.IsNullOrEmpty(model.FooterHint))
                {
                    ink.DrawTextAligned(model.FooterHint, new Win32.Rect(padX, btnY, Math.Max(1, rx - padX - px(6)), btnH), px(11), 400, _tokens.TextTertiaryArgb);
                }
            }

            if (model.CountdownProgress is { } prog)
            {
                int barH = Math.Max(2, px(2));
                int barW = (int)Math.Round(w * Math.Clamp(prog, 0.0, 1.0));
                if (barW > 0)
                {
                    ink.Fill(new Win32.Rect(0, h - barH, barW, barH), _tokens.AccentArgb);
                }
            }
        });
    }

    private void DrawActionButton(CompositionInk ink, IslandActionButton button, Win32.Rect rect, Func<double, int> px)
    {
        if (button.Enabled)
        {
            _hitRegions.Add(new IslandHitRegion(rect, IslandHitKind.ActionButton, button.ActionId));
        }

        bool hovered = string.Equals(_hoveredHitId, button.ActionId, StringComparison.Ordinal);
        bool pressed = string.Equals(_pressedHitId, button.ActionId, StringComparison.Ordinal);

        if (pressed)
        {
            int inset = Math.Max(1, px(1));
            rect = new Win32.Rect(rect.Left + inset, rect.Top + inset, Math.Max(1, rect.Width - inset * 2), Math.Max(1, rect.Height - inset * 2));
        }

        uint bg = button.Style switch
        {
            IslandActionStyle.Accent => hovered ? _tokens.AccentHoverArgb : _tokens.AccentArgb,
            IslandActionStyle.Ghost => pressed ? _tokens.SubtleActiveArgb : hovered ? _tokens.SubtleHoverArgb : 0u,
            _ => pressed ? _tokens.SubtleActiveArgb : hovered ? _tokens.SubtleHoverArgb : _tokens.SubtleFillArgb,
        };

        uint fg = button.Style == IslandActionStyle.Accent ? _tokens.AccentTextArgb : _tokens.TextPrimaryArgb;
        if (bg != 0) ink.Fill(rect, bg, px(5));
        if (button.Style == IslandActionStyle.Standard) ink.Stroke(rect, px(5), 1f, _tokens.ControlBorderArgb);
        ink.DrawText(button.Label, rect, px(12), button.Style == IslandActionStyle.Accent ? 600 : 500, fg, centered: true, middle: true, family: "Segoe UI Variable");
    }

    private static (float Width, float Height, float Radius) TargetGeometry(IslandActiveView view)
    {
        if (view.Kind == IslandRenderKind.MediaCompact)
        {
            return (IslandMediaPreview.CompactWidth, IslandMediaPreview.CompactHeight, CompactRadiusDip);
        }

        if (view.Kind == IslandRenderKind.MediaExpanded)
        {
            return (IslandMediaPreview.ExpandedWidth, IslandMediaPreview.ExpandedHeight, ExpandedRadiusDip);
        }

        if (view.Expanded is { } expanded)
        {
            return ((float)expanded.WidthDip, (float)expanded.HeightDip, ExpandedRadiusDip);
        }

        return (IslandMediaPreview.CompactWidth, IslandMediaPreview.CompactHeight, CompactRadiusDip);
    }

    private void UpdateScaleTargets()
    {
        float target = !_viewVisible
            ? HiddenScale
            : _viewCompact && _pressed
                ? PressedScale
                : 1f;
        _scaleX.SetTarget(target);
        _scaleY.SetTarget(target);
        if (_reduced)
        {
            _scaleX.Snap(target);
            _scaleY.Snap(target);
        }
    }

    private void ApplyAppleImpulse(float vx = 0f, float vy = 0f, float vsx = 0f, float vsy = 0f)
    {
        if (_reduced)
        {
            return;
        }

        _offsetXDip.Impulse(vx);
        _offsetYDip.Impulse(vy);
        _scaleX.Impulse(vsx);
        _scaleY.Impulse(vsy);
    }

    private bool AdvanceSprings(float deltaSeconds)
    {
        bool active = false;
        active |= _widthDip.Advance(deltaSeconds);
        active |= _heightDip.Advance(deltaSeconds);
        active |= _radius.Advance(deltaSeconds);
        active |= _offsetXDip.Advance(deltaSeconds);
        active |= _offsetYDip.Advance(deltaSeconds);
        active |= _scaleX.Advance(deltaSeconds);
        active |= _scaleY.Advance(deltaSeconds);
        active |= _opacity.Advance(deltaSeconds);
        active |= _mix.Advance(deltaSeconds);
        active |= _contentOpacity.Advance(deltaSeconds);
        active |= _contentOffsetY.Advance(deltaSeconds);
        return active;
    }

    private bool AllSpringsSettled() =>
        _widthDip.IsSettled &&
        _heightDip.IsSettled &&
        _radius.IsSettled &&
        _offsetXDip.IsSettled &&
        _offsetYDip.IsSettled &&
        _scaleX.IsSettled &&
        _scaleY.IsSettled &&
        _opacity.IsSettled &&
        _mix.IsSettled &&
        _contentOpacity.IsSettled &&
        _contentOffsetY.IsSettled;

    private void SnapSprings()
    {
        _widthDip.Snap(_widthDip.Target);
        _heightDip.Snap(_heightDip.Target);
        _radius.Snap(_radius.Target);
        _offsetXDip.Snap(_offsetXDip.Target);
        _offsetYDip.Snap(_offsetYDip.Target);
        _scaleX.Snap(_scaleX.Target);
        _scaleY.Snap(_scaleY.Target);
        _opacity.Snap(_opacity.Target);
        _mix.Snap(_mix.Target);
        _contentOpacity.Snap(_contentOpacity.Target);
        _contentOffsetY.Snap(_contentOffsetY.Target);
        _springActive = false;
    }

    public void Dispose()
    {
        _media.Dispose();
        _noiseOverlay.Dispose();
        _contentCanvas.Dispose();
        _outerBorderVisual.Dispose();
        _outerBorderShape.Dispose();
        _outerBorderGeometry.Dispose();
        _outerBorderBrush.Dispose();
        _surfaceFillVisual.Dispose();
        _surfaceFillBrush.Dispose();
        _shellClip.Dispose();
        _shellGeometry.Dispose();
        _shellClipContainer.Dispose();
        _shadowVisual.Dispose();
        _dropShadow.Dispose();
        _shellPivot.Dispose();
    }
}
