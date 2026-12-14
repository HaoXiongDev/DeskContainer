using System.Numerics;
using DeskContainer.Core;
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
    private readonly SpriteVisual _topHighlightVisual;
    private readonly CompositionColorBrush _topHighlightBrush;

    private readonly List<IslandHitRegion> _hitRegions = [];

    private readonly IslandMediaPreview _media;
    private InterruptibleTween _mix = new(0);
    private InterruptibleTween _radius = new(16);
    private InterruptibleTween _press = new(1);
    private bool _reduced;
    public int CornerRadius { get; private set; }
    private InterruptibleTween _widthDip = new(IslandMediaPreview.CompactWidth);
    private InterruptibleTween _heightDip = new(IslandMediaPreview.CompactHeight);
    private InterruptibleTween _offsetYDip = new(-48);
    private InterruptibleTween _opacity = new(0);
    private InterruptibleTween _contentOpacity = new(1);
    private InterruptibleTween _contentOffsetY = new(0);

    private string _lastContentKey = "";
    private bool _noiseRendered;
    private Win32.Rect _inputBounds;
    private uint _dpi = 96;
    private IslandThemeTokens _tokens;
    private string? _hoveredHitId;
    private string? _pressedHitId;

    public bool IsAnimating =>
        _mix.IsRunning || _radius.IsRunning || _press.IsRunning ||
        _widthDip.IsRunning ||
        _heightDip.IsRunning ||
        _offsetYDip.IsRunning ||
        _opacity.IsRunning ||
        _contentOpacity.IsRunning ||
        _contentOffsetY.IsRunning;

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

        _topHighlightBrush = compositor.CreateColorBrush(CompositionInk.ColorOf(initialTokens.TopHighlightArgb));
        _topHighlightVisual = compositor.CreateSpriteVisual();
        _topHighlightVisual.Brush = _topHighlightBrush;
        _shellClipContainer.Children.InsertAtTop(_topHighlightVisual);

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
        _topHighlightBrush.Color = CompositionInk.ColorOf(tokens.TopHighlightArgb);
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
        bool reducedMotion,
        bool fastHotkeyWake = false)
    {
        _reduced = reducedMotion;
        bool compact = view.Kind == IslandRenderKind.MediaCompact;
        bool media = compact || view.Kind == IslandRenderKind.MediaExpanded;
        float targetW = media ? compact ? IslandMediaPreview.CompactWidth : IslandMediaPreview.ExpandedWidth
            : (float)(view.Expanded?.WidthDip ?? _widthDip.Target);
        float targetH = media ? compact ? IslandMediaPreview.CompactHeight : IslandMediaPreview.ExpandedHeight
            : (float)(view.Expanded?.HeightDip ?? _heightDip.Target);
        float targetY = visible ? (float)IslandOcclusionStateMachine.DefaultTopMarginDip : -64f;
        float targetOpacity = !visible ? 0f : ghostPass ? 0.22f : 1f;
        float morphDur = fastHotkeyWake ? 0.11f : 0.43f;
        const IslandEaseKind ease = IslandEaseKind.Smooth;
        float posDur = visible ? morphDur : IslandMotionMath.ExitDurationSeconds;
        float opDur = visible ? 0.24f : IslandMotionMath.ExitDurationSeconds;

        if (media) _mix.Retarget(compact ? 0 : 1, 0.3f, ease, reducedMotion);
        _radius.Retarget(compact ? 16 : 12, morphDur, IslandEaseKind.AppleSpring, reducedMotion);
        _widthDip.Retarget(targetW, morphDur, IslandEaseKind.AppleSpring, reducedMotion);
        _heightDip.Retarget(targetH, morphDur, IslandEaseKind.AppleSpring, reducedMotion);
        _offsetYDip.Retarget(targetY, posDur, ease, reducedMotion);
        _opacity.Retarget(targetOpacity, opDur, ease, reducedMotion);

        if (!string.Equals(_lastContentKey, view.ContentKey, StringComparison.Ordinal))
        {
            _lastContentKey = view.ContentKey;
            if (!media && visible && !reducedMotion && !fastHotkeyWake)
            {
                _contentOpacity.Snap(0f);
                _contentOpacity.Retarget(1f, 0.16f, IslandEaseKind.FluentDecelerate);
                _contentOffsetY.Snap(-4f);
                _contentOffsetY.Retarget(0f, 0.16f, IslandEaseKind.FluentDecelerate);
            }
            else
            {
                _contentOpacity.Snap(1f);
                _contentOffsetY.Snap(0f);
            }
        }
    }

    public void SetPressed(bool pressed) =>
        _press.Retarget(pressed ? 0.955f : 1, 0.22f, IslandEaseKind.AppleSpring, _reduced);

    public Win32.Rect RenderFrame(
        float deltaSeconds,
        MonitorGeometry monitor,
        IslandActiveView view,
        bool visible)
    {
        _dpi = monitor.Dpi;
        _mix.Advance(deltaSeconds);
        _radius.Advance(deltaSeconds);
        _press.Advance(deltaSeconds);
        _widthDip.Advance(deltaSeconds);
        _heightDip.Advance(deltaSeconds);
        _offsetYDip.Advance(deltaSeconds);
        _opacity.Advance(deltaSeconds);
        _contentOpacity.Advance(deltaSeconds);
        _contentOffsetY.Advance(deltaSeconds);

        int Px(double dip) => LayoutScale.ToPixels(dip, _dpi);

        float shellW = MathF.Max(1f, Px(_widthDip.Value));
        float shellH = MathF.Max(1f, Px(_heightDip.Value));
        float shellR = Math.Clamp(Px(_radius.Value), 0f, MathF.Min(shellW, shellH) / 2f);
        int shadowPad = Px(ShadowMarginDip);

        bool shellVisible = _opacity.Value > 0.01f;
        bool anyVisualVisible = shellVisible || visible;

        int centerX = monitor.WorkArea.Left + monitor.WorkArea.Width / 2;
        int shellScreenLeft = (int)MathF.Round(centerX - shellW / 2f);
        int shellScreenTop = monitor.WorkArea.Top + (int)MathF.Round(Px(_offsetYDip.Value));

        // Keep the swap chain stationary while the centered shell morphs.
        int canvasW = Math.Max(Px(448), (int)shellW) + shadowPad * 2;
        int canvasLeft = centerX - canvasW / 2;
        int canvasTop = monitor.WorkArea.Top;
        int canvasH = Math.Max(Px(200), shellScreenTop + (int)shellH - canvasTop) + shadowPad;

        _host.SetVisualBounds(new Win32.Rect(canvasLeft, canvasTop, canvasW, canvasH), anyVisualVisible);

        float shellLeft = shellScreenLeft - canvasLeft;
        float shellTop = shellScreenTop - canvasTop;

        _shellPivot.Offset = new Vector3(shellLeft, shellTop, 0);
        _shellPivot.Size = new Vector2(shellW, shellH);
        _shellPivot.CenterPoint = new Vector3(shellW / 2, shellH / 2, 0);
        _shellPivot.Scale = new Vector3(_press.Value, _press.Value, 1);
        _shellPivot.Opacity = Math.Clamp(_opacity.Value, 0f, 1f);
        _shellPivot.IsVisible = shellVisible;

        _shadowVisual.Size = new Vector2(shellW, shellH);
        _dropShadow.BlurRadius = Px(36);
        _dropShadow.Offset = new Vector3(0, Px(14), 0);
        _dropShadow.Opacity = _tokens.IsLight ? 0.24f : 0.46f;

        _shellClipContainer.Size = new Vector2(shellW, shellH);
        _shellGeometry.Size = new Vector2(shellW, shellH);
        _shellGeometry.CornerRadius = new Vector2(shellR);
        _surfaceFillVisual.Size = new Vector2(shellW, shellH);

        EnsureNoiseTexture(Px(120));
        _noiseOverlay.Visual.Scale = new Vector3(shellW / _noiseOverlay.Visual.Size.X, shellH / _noiseOverlay.Visual.Size.Y, 1);
        _noiseOverlay.Visual.IsVisible = !_tokens.HighContrast;

        _topHighlightVisual.Offset = new Vector3(shellR * 0.45f, 1f, 0);
        _topHighlightVisual.Size = new Vector2(MathF.Max(0, shellW - shellR * 0.9f), 1f);

        const float stroke = 1f;
        _outerBorderVisual.Size = new Vector2(shellW, shellH);
        _outerBorderGeometry.Offset = new Vector2(stroke / 2f);
        _outerBorderGeometry.Size = new Vector2(MathF.Max(0, shellW - stroke), MathF.Max(0, shellH - stroke));
        _outerBorderGeometry.CornerRadius = new Vector2(MathF.Max(0, shellR - stroke / 2f));
        _outerBorderShape.StrokeThickness = stroke;

        int drawW = Math.Max(1, (int)MathF.Ceiling(shellW));
        int drawH = Math.Max(1, (int)MathF.Ceiling(shellH));
        _contentCanvas.Visual.Opacity = _contentOpacity.Value;
        _contentCanvas.Visual.Offset = new Vector3(0, Px(_contentOffsetY.Value), 0);
        _contentCanvas.Visual.IsVisible = view.Expanded is not null;
        _hitRegions.Clear();
        if (view.Kind is IslandRenderKind.MediaCompact or IslandRenderKind.MediaExpanded)
        {
            _media.Render(new Vector2(shellW, shellH), _dpi, _tokens, _reduced, _mix.Value);
            _hitRegions.Add(new IslandHitRegion(new Win32.Rect(0, 0, drawW, drawH), IslandHitKind.ShellBody, null));
            if (view.Kind == IslandRenderKind.MediaExpanded && _mix.Value > 0.9f)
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

        CornerRadius = (int)MathF.Round(shellR * _press.Value);
        int dx = (int)MathF.Round(drawW * (1 - _press.Value) / 2);
        int dy = (int)MathF.Round(drawH * (1 - _press.Value) / 2);
        _host.UpdateBackdrop(new Win32.Rect((int)shellLeft + dx, (int)shellTop + dy, drawW - 2 * dx, drawH - 2 * dy),
            CornerRadius, _showGlass && _opacity.Value > 0.8f);
        _host.CommitFrame();
        _inputBounds = new Win32.Rect(shellScreenLeft + dx, shellScreenTop + dy, drawW - 2 * dx, drawH - 2 * dy);
        return _inputBounds;
    }

    public IslandHitRegion? HitTest(Win32.Point localPoint)
    {
        // Capture also delivers releases outside the rounded window.
        int width = _inputBounds.Width;
        int height = _inputBounds.Height;
        if (localPoint.X < 0 || localPoint.X >= width || localPoint.Y < 0 || localPoint.Y >= height) return null;
        float radius = Math.Min(CornerRadius, Math.Min(width, height) / 2f);
        float x = Math.Max(radius - Math.Min(localPoint.X + 0.5f, width - localPoint.X - 0.5f), 0);
        float y = Math.Max(radius - Math.Min(localPoint.Y + 0.5f, height - localPoint.Y - 0.5f), 0);
        if (x * x + y * y > radius * radius) return null;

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

    public void Dispose()
    {
        _media.Dispose();
        _noiseOverlay.Dispose();
        _contentCanvas.Dispose();
        _outerBorderVisual.Dispose();
        _outerBorderShape.Dispose();
        _outerBorderGeometry.Dispose();
        _outerBorderBrush.Dispose();
        _topHighlightVisual.Dispose();
        _topHighlightBrush.Dispose();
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
