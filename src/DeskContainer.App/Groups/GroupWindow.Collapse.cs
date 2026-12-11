using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow
{
    private const int CollapseHit = 7, OutsideHit = -1;
    private const float DepthFadeSeconds = 0.16f;
    private bool _collapseEnabled, _temporaryExpanded, _trackingMouse, _foregroundDirty = true;
    private CollapseAnimationSpeed _collapseSpeed;
    private GroupCompositionFrame? _compositionFrame;
    private int _foregroundHeight, _expandOffset;
    private bool _foregroundHeaderHidden;
    private long _animationTimestamp;
    private GroupSpring _openness = new(1), _depth = new(0);
    private float _opacity = 1, _opacityFrom = 1, _opacityTarget = 1, _opacityElapsed = DepthFadeSeconds;
    private float _cardX, _cardY, _cardWidth, _cardHeight, _cardScale = 1, _cardProgress = 1;
    private Win32.Rect _layoutBounds;

    public Win32.Rect ExpandedBounds => _layoutBounds;
    public bool IsCollapsed => _collapseEnabled && _openness.Target == 0;
    public bool IsTemporaryExpanded => _temporaryExpanded;
    public bool CanCollapse => _collapseEnabled;
    public bool KeepsDepthOrder => _depth.Value > 0 || _depth.Target > 0 || _openness.IsMoving;
    public Win32.Rect RestingBounds => LayoutFootprint(_layoutBounds);
    private int HeaderHeight => Math.Min(_layoutBounds.Height, Scale(GroupGridLayout.HeaderHeight));
    private int CollapseControlsWidth => _collapseEnabled ? Scale(68) : 0;
    private bool Animating => _openness.IsMoving || _depth.IsMoving || _opacity != _opacityTarget;

    public void ConfigureCollapse(bool enabled, CollapseAnimationSpeed speed)
    {
        _collapseSpeed = speed;
        if (_collapseEnabled == enabled) return;
        _collapseEnabled = enabled;
        _temporaryExpanded = false;
        _expandOffset = 0;
        _animationTimestamp = 0;
        if (enabled)
        {
            UpdateExpansionDirection();
            _openness = new(Anchor.IsCollapsed ? 0 : 1);
        }
        else
        {
            _openness = new(1);
            _depth = new(0);
            _opacity = _opacityFrom = _opacityTarget = 1;
            _opacityElapsed = DepthFadeSeconds;
        }
        EnsureActiveTabVisible(Client.Width);
        Invalidate();
    }

    public void SetDepth(int depth)
    {
        if (!_collapseEnabled || _depth.Target == depth) return;
        _depth.Retarget(depth);
        _opacityFrom = _opacity;
        _opacityTarget = depth < 0 ? 0.5f : 1;
        _opacityElapsed = 0;
        if (!ScheduleAnimation()) RenderFrame();
    }

    public void DismissTemporaryExpansion()
    {
        if (!_temporaryExpanded) return;
        _temporaryExpanded = false;
        SetOpen(false);
    }

    public void BeginPointerTracking()
    {
        if (!_trackingMouse) _trackingMouse = Win32.TrackMouseLeave(Handle);
    }

    private void ToggleCollapse()
    {
        if (IsCollapsed)
        {
            _temporaryExpanded = true;
            SetOpen(true);
        }
        else if (_temporaryExpanded) DismissTemporaryExpansion();
        else _actions.SaveGroupCollapse(this, collapsed: true);
    }

    private void ApplyCollapsePreference(bool previous)
    {
        if (!_collapseEnabled || previous == Anchor.IsCollapsed) return;
        bool wasTemporary = _temporaryExpanded;
        _temporaryExpanded = false;
        if (wasTemporary && !Anchor.IsCollapsed)
            _actions.GroupPresentationChanged(this, opened: false);
        SetOpen(!Anchor.IsCollapsed);
    }

    private void SetOpen(bool open)
    {
        float target = open ? 1 : 0;
        if (_openness.Target == target) return;
        // Keep the same anchor when a closing spring reverses before reaching the title bar.
        if (open && !_openness.IsMoving) UpdateExpansionDirection();
        _openness.Retarget(target);
        _foregroundDirty = true;
        AppLog.Write("INFO", $"分组 {Anchor.Id} {(open ? (_expandOffset < 0 ? "向上展开" : "向下展开") : "收起")}。");
        _actions.GroupPresentationChanged(this, opened: open);
        ScheduleAnimation();
        RenderFrame();
    }

    private void UpdateExpansionDirection()
    {
        if (!_collapseEnabled) return;
        var anchor = new Win32.Point(_layoutBounds.Left + _layoutBounds.Width / 2, _layoutBounds.Top + HeaderHeight / 2);
        if (DesktopCoordinates.GetWorkArea(Handle, anchor) is { } workArea)
            _expandOffset = GroupCollapse.ExpandedTop(_layoutBounds.ToLayout(), HeaderHeight, workArea.ToLayout()) - _layoutBounds.Top;
    }

    private Win32.Rect LayoutFootprint(Win32.Rect bounds)
    {
        if (!_collapseEnabled) return bounds;
        return IsCollapsed
            ? new(bounds.Left, bounds.Top, bounds.Width, HeaderHeight)
            : new(bounds.Left, bounds.Top + _expandOffset, bounds.Width, bounds.Height);
    }

    private bool ScheduleAnimation()
    {
        if (!DesktopAppearance.ClientAnimationsEnabled)
            SettleAnimation();
        if (!Animating)
        {
            _animationTimestamp = 0;
            return false;
        }
        if (_animationTimestamp == 0) _animationTimestamp = Stopwatch.GetTimestamp();
        _actions.RequestGroupAnimation();
        return true;
    }

    private void SettleAnimation()
    {
        _openness.Settle();
        _depth.Settle();
        _opacity = _opacityTarget;
        _opacityElapsed = DepthFadeSeconds;
        _animationTimestamp = 0;
    }

    public bool AdvanceAnimation(long timestamp)
    {
        if (!Animating) return false;
        float seconds = (float)Stopwatch.GetElapsedTime(_animationTimestamp, timestamp).TotalSeconds;
        _animationTimestamp = timestamp;
        var (response, damping) = _collapseSpeed == CollapseAnimationSpeed.Fast ? (0.24f, 0.88f) : (0.36f, 0.82f);
        _openness.Advance(seconds, response, damping);
        _depth.Advance(seconds, 0.24f, 0.88f);
        if (_opacity != _opacityTarget)
        {
            _opacityElapsed = Math.Min(DepthFadeSeconds, _opacityElapsed + Math.Max(0, seconds));
            float t = _opacityElapsed / DepthFadeSeconds;
            _opacity = t >= 1 ? _opacityTarget : _opacityFrom + (_opacityTarget - _opacityFrom) * t * t * (3 - 2 * t);
        }
        if (!Animating) _animationTimestamp = 0;
        RenderFrame();
        return Animating;
    }

    private bool RenderCompositionFrame(Win32.Rect bounds, int header, int transparency, GroupPalette palette, uint borderColor,
        bool highlight, GroupDropCue cue, GroupContact? contact, bool hideHeader)
    {
        float progress = Math.Clamp(_openness.Value, 0, 1);
        int sourceHeight = _openness.IsMoving || !IsCollapsed ? bounds.Height : header;
        float height = header + (bounds.Height - header) * progress;
        float top = bounds.Top + _expandOffset * progress;
        float depth = Math.Clamp(_depth.Value, -1, 1);
        float scale = 1 + depth * (depth < 0 ? 0.04f : 0.02f);
        float width = bounds.Width * scale;
        float scaledHeight = height * scale;
        float left = bounds.Left + (bounds.Width - width) / 2;
        float y = top + (height - scaledHeight) * (depth < 0 ? 0.5f : _expandOffset < 0 ? 1 : 0);
        // Keep the title at the same offset inside the HWND as the upper edge moves.
        int canvasTop = (int)MathF.Floor(top);
        int canvasBottom = _openness.IsMoving ? Math.Max(bounds.Top + header, bounds.Bottom + _expandOffset)
            : (int)MathF.Ceiling(top + height);
        int padX = _collapseEnabled ? 2 + (int)Math.Ceiling(bounds.Width * 0.01) : 0;
        int padY = _collapseEnabled ? 2 + (int)Math.Ceiling(bounds.Height * 0.02) : 0;
        var canvas = new Win32.Rect(bounds.Left - padX, canvasTop - padY, bounds.Width + 2 * padX,
            canvasBottom - canvasTop + 2 * padY);

        _compositionFrame ??= new(_window);
        bool hideTitle = hideHeader || cue != GroupDropCue.None;
        if (_foregroundDirty || _foregroundHeaderHidden != hideTitle || (!hideTitle && _compositionFrame.Header.NeedsRedraw))
        {
            if (hideTitle) _compositionFrame.Header.Clear();
            else _compositionFrame.Header.Draw(bounds.Width, header, ink => DrawGroupHeader(ink, bounds.Width, header, palette));
            _foregroundHeaderHidden = hideTitle;
        }
        if (_foregroundDirty || _foregroundHeight != sourceHeight || (sourceHeight > header && _compositionFrame.Content.NeedsRedraw))
        {
            if (sourceHeight > header)
                _compositionFrame.Content.Draw(bounds.Width, sourceHeight - header,
                    ink => _grid.Paint(ink, Client, _visibleMembers, Scale, header, _insertBefore));
            else _compositionFrame.Content.Clear();
            _foregroundHeight = sourceHeight;
        }
        _foregroundDirty = false;
        float raised = Math.Max(0, depth);
        int bodyAlpha = Math.Max(1, GroupAppearanceSettings.GetBackgroundAlpha(transparency));
        int titleAlpha = Math.Max(1, GroupAppearanceSettings.GetTitleBarAlpha(transparency));
        uint body = MixColor(palette.Body, _light ? 0xD0C8BEu : 0x32302Du, raised);
        uint title = MixColor(palette.Header, _light ? 0xC5BDB3u : 0x2B2926u, raised);
        uint outline = highlight ? borderColor : MixColor(borderColor, 0xE7D4C3, raised * 0.75f);
        int outlineAlpha = highlight ? 255 : (int)(210 - 30 * raised);
        float inputRadius = Math.Max(_collapseEnabled ? Scale(4) : 0,
            Scale(GroupAppearanceSettings.GetCornerRadiusDip(_appearance.CornerStyle)));
        float radius = hideTitle ? Math.Max(inputRadius, Scale(14)) : inputRadius;
        uint bodyColor = GroupCompositionFrame.Argb(body, (int)Math.Round(bodyAlpha + (204 - bodyAlpha) * raised));
        _compositionFrame.Present(canvas, left - canvas.Left, y - canvas.Top, bounds.Width, height,
            scale, header, progress, radius, inputRadius, _opacity, bodyColor,
            hideTitle ? bodyColor : GroupCompositionFrame.Argb(title, (int)Math.Round(titleAlpha + (204 - titleAlpha) * raised)),
            GroupCompositionFrame.Argb(outline, outlineAlpha));
        _compositionFrame.SetSnapGlow(_horizontalGlow.Sample(Environment.TickCount64),
            _verticalGlow.Sample(Environment.TickCount64), left, y, bounds.Width, height, scale, Scale(26));
        _compositionFrame.SetDropFeedback(cue, contact, left, y, bounds.Width, height, scale, _dpi);
        UpdateCardGeometry(left, y, width, scaledHeight, scale, progress);
        return true;
    }

    private static uint MixColor(uint start, uint end, float progress)
    {
        uint result = 0;
        for (int shift = 0; shift <= 16; shift += 8)
        {
            float from = start >> shift & 255, to = end >> shift & 255;
            result |= (uint)MathF.Round(from + (to - from) * progress) << shift;
        }
        return result;
    }

    private void UpdateCardGeometry(float x, float y, float width, float height, float scale, float progress) =>
        (_cardX, _cardY, _cardWidth, _cardHeight, _cardScale, _cardProgress) = (x, y, width, height, scale, progress);

    private Win32.Point CardPoint(Win32.Point screen) =>
        new((int)MathF.Floor((screen.X - _cardX) / _cardScale), (int)MathF.Floor((screen.Y - _cardY) / _cardScale));

    private Win32.Point CardToScreen(Win32.Point client) =>
        new((int)MathF.Round(_cardX + client.X * _cardScale), (int)MathF.Round(_cardY + client.Y * _cardScale));

    private Win32.Point ContentPoint(Win32.Point point)
    {
        float scale = 0.94f + 0.06f * _cardProgress;
        return new((int)MathF.Floor((point.X - Client.Width * (1 - scale) / 2) / scale),
            HeaderHeight + (int)MathF.Floor((point.Y - HeaderHeight) / scale));
    }

    private Win32.Rect ContentRectToScreen(Win32.Rect rect)
    {
        float scale = 0.94f + 0.06f * _cardProgress;
        float x = (rect.Left * scale + Client.Width * (1 - scale) / 2) * _cardScale + _cardX;
        float y = ((rect.Top - HeaderHeight) * scale + HeaderHeight) * _cardScale + _cardY;
        return new((int)MathF.Round(x), (int)MathF.Round(y), Math.Max(1, (int)MathF.Round(rect.Width * scale * _cardScale)),
            Math.Max(1, (int)MathF.Round(rect.Height * scale * _cardScale)));
    }

    private void DrawGroupHeader(CompositionInk ink, int width, int header, GroupPalette palette)
    {
        uint foreground = palette.Text;
        int titleWidth = width - CollapseControlsWidth;
        if (Tabs.Count > 1) DrawTabs(ink, width, header, palette);
        else
        {
            DrawLabel(ink, Group.Title, new(Scale(12), 0, titleWidth - Scale(24), header), 14, 600, foreground);
        }
        if (!_collapseEnabled) return;
        var badge = new Win32.Rect(titleWidth, (header - Scale(20)) / 2, Scale(40), Scale(20));
        ink.Fill(badge, GroupCompositionFrame.Argb(MixColor(palette.Header, palette.Border, 0.52f)), Scale(10));
        DrawLabel(ink, _visibleMembers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            badge, 11, 500, palette.SecondaryText, centered: true);
        float x = width - Scale(17), y = header / 2f, half = Scale(4);
        float tip = IsCollapsed ? Scale(2) : -Scale(2);
        uint arrow = GroupCompositionFrame.Argb(palette.SecondaryText);
        ink.Line(new(x - half, y - tip), new(x, y + tip), 1.4f, arrow);
        ink.Line(new(x, y + tip), new(x + half, y - tip), 1.4f, arrow);
    }
}
