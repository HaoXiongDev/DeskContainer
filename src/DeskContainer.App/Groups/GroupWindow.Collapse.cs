using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow
{
    private const int OutsideHit = -1;
    private const int TitleFontDip = 14, TitleFontWeight = 600;
    private const float DepthFadeSeconds = 0.16f, RippleDurationSeconds = 0.58f, StaggerStepSeconds = 0.04f, StaggerItemSeconds = 0.38f, StaggerHighlightSeconds = 1.05f;
    private bool _collapseEnabled, _temporaryExpanded, _trackingMouse, _foregroundDirty = true;
    private CollapseAnimationSpeed _collapseSpeed;
    private GroupCompositionFrame? _compositionFrame;
    private int _foregroundHeight, _expandOffset;
    private bool _foregroundHeaderHidden;
    private long _animationTimestamp, _rippleStartTimestamp, _staggerStartTimestamp;
    private Win32.Point _rippleScreenOrigin;
    private readonly Dictionary<string, int> _staggerOrder = new(StringComparer.OrdinalIgnoreCase);
    private GroupSpring _openness = new(1), _depth = new(0), _mergeScale = new(1);
    private GroupSpring _ghostProgress = new(0), _pocketProgress = new(0), _mergeBounce = new(0);
    private float _opacity = 1, _opacityFrom = 1, _opacityTarget = 1, _opacityElapsed = DepthFadeSeconds;
    private float _cardX, _cardY, _cardWidth, _cardHeight, _cardScale = 1, _cardProgress = 1, _cardRadius;
    private Win32.Rect _layoutBounds;

    public Win32.Rect ExpandedBounds => _layoutBounds;
    public bool IsCollapsed => _collapseEnabled && _openness.Target == 0;
    public bool IsTemporaryExpanded => _temporaryExpanded;
    public bool CanCollapse => _collapseEnabled;
    public bool KeepsDepthOrder => _depth.Value > 0 || _depth.Target > 0 || _openness.IsMoving;
    public Win32.Rect RestingBounds => LayoutFootprint(_layoutBounds);
    private int HeaderHeight => Math.Min(_layoutBounds.Height, Scale(GroupGridLayout.HeaderHeight));
    private int CollapseControlsWidth => _collapseEnabled ? Scale(52) : 0;
    private bool Animating => _openness.IsMoving || _depth.IsMoving || _mergeScale.IsMoving ||
        _ghostProgress.IsMoving || _pocketProgress.IsMoving || _mergeBounce.IsMoving ||
        _pocketProgress.Value > 0.01f || _rippleStartTimestamp != 0 || _staggerStartTimestamp != 0 ||
        _opacity != _opacityTarget;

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
            _opacity = _opacityFrom = _opacityTarget = DesiredOpacity();
            _opacityElapsed = DepthFadeSeconds;
        }
        EnsureActiveTabVisible(Client.Width);
        Invalidate();
    }

    public void SetDepth(int depth)
    {
        if (!_collapseEnabled || _depth.Target == depth) return;
        _depth.Retarget(depth);
        RetargetOpacity();
    }

    private float DesiredOpacity()
    {
        if (_mergeContact.HasValue || _fileDropContact.HasValue || _itemDropContact.HasValue) return 1f;
        if (_reflectedContact.HasValue) return 0.94f;
        return _collapseEnabled && _depth.Target < 0 ? 0.5f : 1f;
    }

    private void UpdateMergeVisualState()
    {
        bool isPocket = _mergeContact.HasValue || _fileDropContact.HasValue || _itemDropContact.HasValue;
        _ghostProgress.Retarget(_reflectedContact.HasValue ? 1f : 0f);
        _pocketProgress.Retarget(isPocket ? 1f : 0f);
        _mergeScale.Retarget(1f);
        RetargetOpacity();
        if (!ScheduleAnimation()) RenderFrame();
    }

    public void TriggerMergeAccept(Win32.Point dropScreenPoint, IReadOnlyList<string> addedMembers)
    {
        _rippleScreenOrigin = dropScreenPoint;
        _rippleStartTimestamp = Stopwatch.GetTimestamp();
        _mergeBounce.Kick(-0.42f);
        _staggerOrder.Clear();
        for (int i = 0; i < addedMembers.Count; i++)
            _staggerOrder.TryAdd(addedMembers[i], i);
        _staggerStartTimestamp = addedMembers.Count > 0 ? _rippleStartTimestamp : 0;
        _foregroundDirty = true;
        if (!ScheduleAnimation()) RenderFrame();
    }

    private void RetargetOpacity()
    {
        float target = DesiredOpacity();
        if (MathF.Abs(_opacityTarget - target) < 0.0001f) return;
        _opacityFrom = _opacity;
        _opacityTarget = target;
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
        if (_temporaryExpanded) DismissTemporaryExpansion();
        else _actions.SaveGroupCollapse(this, collapsed: !IsCollapsed);
    }

    public void TemporarilyExpand()
    {
        if (!IsCollapsed) return;
        _temporaryExpanded = true;
        SetOpen(true);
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
        _mergeScale.Settle();
        _ghostProgress.Settle();
        _pocketProgress.Settle();
        _mergeBounce.Settle();
        _rippleStartTimestamp = 0;
        _staggerStartTimestamp = 0;
        _staggerOrder.Clear();
        _opacity = _opacityTarget;
        _opacityElapsed = DepthFadeSeconds;
        _animationTimestamp = 0;
    }

    public bool AdvanceAnimation(long timestamp)
    {
        if (!Animating) return false;
        float seconds = (float)Stopwatch.GetElapsedTime(_animationTimestamp, timestamp).TotalSeconds;
        _animationTimestamp = timestamp;
        _openness.Advance(seconds, CollapseResponse(_collapseSpeed), 0.88f);
        _depth.Advance(seconds, 0.24f, 0.88f);
        _mergeScale.Advance(seconds, 0.22f, 0.88f);
        _ghostProgress.Advance(seconds, 0.26f, 0.72f);
        _pocketProgress.Advance(seconds, 0.26f, 0.76f);
        if (_pocketProgress.Target == 0f && !_pocketProgress.IsMoving)
            _mergeIncomingCount = 0;
        _mergeBounce.Advance(seconds, 0.34f, 0.62f);
        if (_rippleStartTimestamp != 0 &&
            Stopwatch.GetElapsedTime(_rippleStartTimestamp, timestamp).TotalSeconds >= RippleDurationSeconds)
            _rippleStartTimestamp = 0;
        if (_staggerStartTimestamp != 0)
        {
            double elapsed = Stopwatch.GetElapsedTime(_staggerStartTimestamp, timestamp).TotalSeconds;
            double totalStagger = Math.Max(0, _staggerOrder.Count - 1) * StaggerStepSeconds + StaggerHighlightSeconds;
            if (elapsed >= totalStagger)
            {
                _staggerStartTimestamp = 0;
                _staggerOrder.Clear();
            }
            _foregroundDirty = true;
        }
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

    internal static float CollapseResponse(CollapseAnimationSpeed speed) => speed == CollapseAnimationSpeed.Fast ? 0.20f : 0.38f;

    private bool RenderCompositionFrame(Win32.Rect bounds, int header, int transparency, GroupPalette palette, uint borderColor,
        bool highlight, GroupDropCue cue, GroupContact? contact, bool hideHeader)
    {
        float progress = Math.Clamp(_openness.Value, 0, 1);
        int sourceHeight = _openness.IsMoving || !IsCollapsed ? bounds.Height : header;
        float height = header + (bounds.Height - header) * progress;
        float top = bounds.Top + _expandOffset * progress;
        float ghost = Math.Clamp(_ghostProgress.Value, 0, 1);
        float pocket = Math.Clamp(_pocketProgress.Value, 0, 1);
        float depth = pocket > 0.01f ? Math.Max(0, Math.Clamp(_depth.Value, -1, 1)) : Math.Clamp(_depth.Value, -1, 1);
        float pocketLift = _collapseEnabled ? 0.02f * pocket : 0f;
        float bounceDelta = _collapseEnabled ? _mergeBounce.Value * 0.08f : Math.Min(0f, _mergeBounce.Value * 0.06f);
        float scale = (1 + depth * (depth < 0 ? 0.04f : 0.02f))
            * Math.Clamp(_mergeScale.Value, 0.9f, 1.05f)
            * (1f + pocketLift + bounceDelta);
        float baseWidth = bounds.Width;
        float baseHeight = height;
        float cardW = baseWidth + (Scale(156) - baseWidth) * ghost;
        float cardH = baseHeight + (Scale(88) - baseHeight) * ghost;
        float scaledWidth = cardW * scale;
        float scaledHeight = cardH * scale;
        float baseLeft = bounds.Left + (bounds.Width - baseWidth * scale) / 2;
        float baseY = top + (height - baseHeight * scale) * (depth < 0 ? 0.5f : _expandOffset < 0 ? 1 : 0);
        float targetGhostLeft = Math.Clamp(_mergePointer.X - scaledWidth / 2f, bounds.Left, Math.Max(bounds.Left, bounds.Right - scaledWidth));
        float targetGhostTop = Math.Clamp(_mergePointer.Y - scaledHeight / 2f, top, Math.Max(top, top + height - scaledHeight));
        float left = baseLeft + (targetGhostLeft - baseLeft) * ghost;
        float y = baseY + (targetGhostTop - baseY) * ghost;

        int leftEdge = (int)MathF.Floor(Math.Min(bounds.Left, left));
        int rightEdge = (int)MathF.Ceiling(Math.Max(bounds.Right, left + scaledWidth));
        int topEdge = (int)MathF.Floor(Math.Min(top, y));
        float baseBottom = _openness.IsMoving
            ? Math.Max(bounds.Top + header, bounds.Bottom + _expandOffset)
            : top + height;
        int bottomEdge = (int)MathF.Ceiling(Math.Max(baseBottom, y + scaledHeight));
        var canvas = new Win32.Rect(leftEdge, topEdge, rightEdge - leftEdge, bottomEdge - topEdge);
        _compositionFrame ??= new(_window);
        bool hideTitle = false;
        if (_foregroundDirty || _foregroundHeaderHidden != hideTitle || (!hideTitle && _compositionFrame.Header.NeedsRedraw))
        {
            if (hideTitle) _compositionFrame.Header.Clear();
            else _compositionFrame.Header.Draw(bounds.Width, header, ink => DrawGroupHeader(ink, bounds.Width, header, palette));
            _foregroundHeaderHidden = hideTitle;
        }
        if (_foregroundDirty || _foregroundHeight != sourceHeight || (sourceHeight > header && _compositionFrame.Content.NeedsRedraw))
        {
            if (sourceHeight > header)
            {
                var animator = BuildStaggerAnimator();
                _compositionFrame.Content.Draw(bounds.Width, sourceHeight - header,
                    ink => _grid.Paint(ink, Client, _visibleMembers, Scale, header, _insertBefore, _dpi, animator));
            }
            else _compositionFrame.Content.Clear();
            _foregroundHeight = sourceHeight;
        }
        _foregroundDirty = false;
        float raised = Math.Max(0, depth);
        int bodyAlpha = Math.Max(1, GroupAppearanceSettings.GetBackgroundAlpha(transparency));
        int titleAlpha = Math.Max(1, GroupAppearanceSettings.GetTitleBarAlpha(transparency));
        uint body = MixColor(palette.Body, _light ? 0xD0C8BEu : 0x32302Du, raised);
        uint title = MixColor(palette.Header, _light ? 0xC5BDB3u : 0x2B2926u, raised);
        uint outline = highlight ? borderColor : MixColor(borderColor, 0xA8C7FAu, raised * 0.55f);
        int outlineAlpha = highlight ? 255 : (int)(210 - 30 * raised);
        float inputRadius = Math.Max(_collapseEnabled ? Scale(4) : 0,
            Scale(GroupAppearanceSettings.GetCornerRadiusDip(_appearance.CornerStyle)));
        float pocketRadius = Math.Max(inputRadius, Scale(28));
        float radius = inputRadius + (pocketRadius - inputRadius) * pocket;
        if (ghost > 0.001f) radius += (Scale(24) - radius) * ghost;

        long tickMs = Environment.TickCount64;
        float breath = 0.5f - 0.5f * MathF.Cos((tickMs % 2200) / 2200f * 2f * MathF.PI);
        float haloOpacity = pocket > 0.01f ? (0.20f + 0.18f * breath) * pocket : 0f;
        float haloThickness = Scale(5);
        uint haloColor = _light ? 0xFF0B57D0u : 0xFFA8C7FAu;

        uint bodyColor = GroupCompositionFrame.Argb(body, (int)Math.Round(bodyAlpha + (204 - bodyAlpha) * raised));
        // Include the transformed card in the HWND region. The window procedure
        // still hit-tests against the rounded interaction geometry.
        float regionLeft = left - canvas.Left;
        float regionTop = y - canvas.Top;
        float regionWidth = scaledWidth;
        float regionHeight = scaledHeight;
        _compositionFrame.Present(canvas, left - canvas.Left, y - canvas.Top, cardW, cardH,
            scale, header, progress, radius, _opacity, bodyColor,
            GroupCompositionFrame.Argb(title, (int)Math.Round(titleAlpha + (204 - titleAlpha) * raised)),
            GroupCompositionFrame.Argb(outline, outlineAlpha),
            ghost, 1f - 0.76f * pocket, 1f - 0.07f * pocket, 1f - 0.55f * pocket,
            1f + pocket, haloColor, haloThickness, haloOpacity,
            regionLeft, regionTop, regionWidth, regionHeight);
        _compositionFrame.SetGhostState(ghost, Group.Title, _visibleMembers, _actions.FindVisual, _light, _dpi, cardW, cardH);
        _compositionFrame.SetSnapGlow(_horizontalGlow.Sample(tickMs),
            _verticalGlow.Sample(tickMs), left, y, cardW, cardH, scale, Scale(18));
        _compositionFrame.SetDropFeedback(cue, contact, left, y, cardW, cardH, scale, _dpi, pocket,
            _mergePointer, _mergeIncomingCount, _visibleMembers.Count + _mergeIncomingCount, _light, tickMs);
        float rippleProgress = _rippleStartTimestamp == 0 ? 0f
            : Math.Clamp((float)Stopwatch.GetElapsedTime(_rippleStartTimestamp, Stopwatch.GetTimestamp()).TotalSeconds / RippleDurationSeconds, 0f, 1f);
        _compositionFrame.SetRipple(rippleProgress, (_rippleScreenOrigin.X - left) / scale, (_rippleScreenOrigin.Y - y) / scale, cardW, cardH, _light);
        UpdateCardGeometry(baseLeft, baseY, baseWidth * scale, baseHeight * scale, scale, progress, inputRadius);
        return true;
    }

    private Func<string, (float Scale, float OffsetY, float Opacity, uint Highlight)>? BuildStaggerAnimator()
    {
        if (_staggerStartTimestamp == 0 || _staggerOrder.Count == 0) return null;
        double elapsed = Stopwatch.GetElapsedTime(_staggerStartTimestamp, Stopwatch.GetTimestamp()).TotalSeconds;
        return name =>
        {
            if (!_staggerOrder.TryGetValue(name, out int idx)) return (1f, 0f, 1f, 0u);
            double local = Math.Max(0, elapsed - idx * StaggerStepSeconds);
            float t = Math.Clamp((float)(local / StaggerItemSeconds), 0f, 1f);
            float ease = 1f - MathF.Pow(1f - t, 3f);
            float overshoot = t < 1f ? MathF.Sin(t * MathF.PI) * 0.12f : 0f;
            float itemScale = 0.55f + 0.45f * ease + overshoot;
            float offsetY = Scale(10) * (1f - ease);
            float fadeT = Math.Clamp((float)(local / StaggerHighlightSeconds), 0f, 1f);
            byte hlAlpha = (byte)Math.Clamp((int)MathF.Round(0.22f * (1f - fadeT) * 255f), 0, 255);
            uint highlight = hlAlpha > 0 ? ((uint)hlAlpha << 24) | (_light ? 0x0B57D0u : 0xA8C7FAu) : 0u;
            return (itemScale, offsetY, Math.Clamp(t * 1.4f, 0f, 1f), highlight);
        };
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

    private void UpdateCardGeometry(float x, float y, float width, float height, float scale, float progress, float radius = 0) =>
        (_cardX, _cardY, _cardWidth, _cardHeight, _cardScale, _cardProgress, _cardRadius) = (x, y, width, height, scale, progress, radius);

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
        if (Tabs.Count > 1) DrawTabs(ink, width, header, palette);
        else
            DrawLabel(ink, Group.Title, GroupTitleBounds(width, header), TitleFontDip, TitleFontWeight, foreground);
        if (!_collapseEnabled) return;
        var badge = new Win32.Rect(width - CollapseControlsWidth, (header - Scale(20)) / 2, Scale(40), Scale(20));
        ink.Fill(badge, GroupCompositionFrame.Argb(MixColor(palette.Header, palette.Border, 0.52f)), Scale(10));
        DrawLabel(ink, _visibleMembers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            badge, 11, 500, palette.SecondaryText, centered: true);
    }

    private Win32.Rect GroupTitleBounds(int width, int header) =>
        new(Scale(12), 0, Math.Max(0, width - CollapseControlsWidth - Scale(24)), header);

    private bool IsGroupTitleName(Win32.Point point)
    {
        var title = GroupTitleBounds(Client.Width, HeaderHeight);
        if (point.X < title.Left || point.X >= title.Right || title.Height <= 0) return false;
        int width = CompositionInk.MeasureLabelWidth(Group.Title, title, Scale(TitleFontDip), TitleFontWeight);
        return point.X < title.Left + width;
    }
}
