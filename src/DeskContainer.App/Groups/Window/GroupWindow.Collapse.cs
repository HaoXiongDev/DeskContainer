using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class GroupWindow
{
    private const int OutsideHit = -1;
    private const int TitleFontDip = 14, TitleFontWeight = 600;
    private bool _collapseEnabled, _temporaryExpanded, _trackingMouse, _foregroundDirty = true;
    private CollapseAnimationSpeed _collapseSpeed;
    private GroupCompositionFrame? _compositionFrame;
    private int _foregroundHeight, _expandOffset;
    private long _animationTimestamp;
    private GroupMotion _openness = new(1), _depth, _pocketProgress, _opacity = new(1);
    private GroupMotion _hover, _lift, _tab = new(1), _snap = new(1);
    private GroupSpring _ghostProgress = new(0);
    private Win32.Point _snapOffset;
    private float _cardX, _cardY, _cardWidth, _cardHeight, _cardProgress = 1, _cardRadius;
    private Win32.Rect _layoutBounds;

    public Win32.Rect ExpandedBounds => _layoutBounds;
    public bool IsCollapsed => _collapseEnabled && _openness.Target == 0;
    public bool IsTemporaryExpanded => _temporaryExpanded;
    public bool CanCollapse => _collapseEnabled;
    public bool KeepsDepthOrder => _depth.Value > 0 || _depth.Target > 0 || _openness.IsMoving;
    public Win32.Rect RestingBounds => LayoutFootprint(_layoutBounds);
    private int HeaderHeight => Math.Min(_layoutBounds.Height, Scale(GroupGridLayout.HeaderHeight));
    private int CollapseControlsWidth(int width) =>
        !_collapseEnabled ? 0 : width >= Scale(140) ? Scale(52) : Tabs.Count > 1 ? 0 : Scale(32);
    private bool Animating => _grid.IsAnimating || _openness.IsMoving || _depth.IsMoving ||
        _ghostProgress.IsMoving || _pocketProgress.IsMoving || _opacity.IsMoving || _hover.IsMoving ||
        _lift.IsMoving || _tab.IsMoving || _snap.IsMoving || ItemMotionActive;

    private Win32.Rect PresentedBounds()
    {
        var bounds = _layoutBounds;
        float remaining = 1 - _snap.Value;
        return new(bounds.Left + (int)MathF.Round(_snapOffset.X * remaining),
            bounds.Top + (int)MathF.Round(_snapOffset.Y * remaining), bounds.Width, bounds.Height);
    }

    public void ConfigureCollapse(bool enabled, CollapseAnimationSpeed speed)
    {
        _collapseSpeed = speed;
        if (_collapseEnabled == enabled) return;
        _collapseEnabled = enabled;
        _temporaryExpanded = false;
        _expandOffset = 0;
        if (enabled)
        {
            UpdateExpansionDirection();
            _openness = new(Anchor.IsCollapsed ? 0 : 1);
        }
        else
        {
            _openness = new(1);
            _depth = new(0);
            _opacity = new(DesiredOpacity());
        }
        EnsureActiveTabVisible(Client.Width);
        Invalidate();
    }

    public void SetDepth(int depth)
    {
        if (!_collapseEnabled || _depth.Target == depth) return;
        _depth.Retarget(depth);
        _opacity.Retarget(DesiredOpacity());
        if (!ScheduleAnimation()) RenderFrame();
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
        _opacity.Retarget(DesiredOpacity());
        if (!ScheduleAnimation()) RenderFrame();
    }

    private void SetHover(bool hovered)
    {
        float target = hovered ? 1 : 0;
        if (_hover.Target == target) return;
        _hover.Retarget(target, GroupMotion.Feedback);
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
        if (!_trackingMouse) _trackingMouse = _window.TrackMouseLeave();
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
        // Preserve the anchor if the user reverses a collapse.
        if (open && !_openness.IsMoving) UpdateExpansionDirection();
        _openness.Retarget(target, CollapseResponse(_collapseSpeed, open));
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
        if (!_actions.ClientAnimationsEnabled)
            SettleAnimation();
        if (!Animating)
        {
            _animationTimestamp = 0;
            return false;
        }
        RequestAnimationFrame();
        return true;
    }

    private void RequestAnimationFrame()
    {
        if (_animationTimestamp == 0) _animationTimestamp = Stopwatch.GetTimestamp();
        _actions.RequestGroupAnimation(Handle);
    }

    private void SettleAnimation()
    {
        _openness.Settle();
        _depth.Settle();
        _ghostProgress.Settle();
        _pocketProgress.Settle();
        _opacity.Settle();
        _hover.Settle();
        _lift.Settle();
        _tab.Settle();
        _snap.Settle();
        SettleItemMotion();
        if (!_grid.IsAnimating) _animationTimestamp = 0;
    }

    public bool AdvanceAnimation(long timestamp)
    {
        if (!Animating)
        {
            _animationTimestamp = 0;
            return false;
        }
        float seconds = (float)Stopwatch.GetElapsedTime(_animationTimestamp, timestamp).TotalSeconds;
        _animationTimestamp = timestamp;
        // Pixel scrolling follows wheel input even when decorative animations are disabled.
        if (_grid.AdvanceScroll(seconds)) _foregroundHeight = -1;
        _openness.Advance(seconds);
        _depth.Advance(seconds);
        _hover.Advance(seconds);
        _lift.Advance(seconds);
        _tab.Advance(seconds);
        _snap.Advance(seconds);
        _opacity.Advance(seconds);
        _ghostProgress.Advance(seconds, GroupMotion.Normal, 0.92f);
        _pocketProgress.Advance(seconds);
        if (_pocketProgress.Target == 0f && !_pocketProgress.IsMoving)
            _mergeIncomingCount = 0;
        AdvanceItemMotion(seconds);
        if (!Animating) _animationTimestamp = 0;
        RenderFrame();
        return Animating;
    }

    internal static float CollapseResponse(CollapseAnimationSpeed speed, bool open) =>
        speed == CollapseAnimationSpeed.Fast
            ? open ? GroupMotion.Fast : GroupMotion.Feedback
            : open ? GroupMotion.Normal : GroupMotion.Fast;

    // Moving the HWND and resizing the composition visual can land on different
    // frames. Keep the reserved origin and reflow content at the card width.
    internal static Win32.Rect ReserveResizeCanvas(Win32.Rect canvas, Win32.Rect card)
    {
        card.Left = Math.Min(canvas.Left, card.Left);
        card.Top = Math.Min(canvas.Top, card.Top);
        card.Bottom = Math.Max(canvas.Bottom, card.Bottom);
        return card;
    }

    private bool RenderCompositionFrame(Win32.Rect bounds, int header, int transparency, GroupPalette palette,
        GroupDropCue cue, GroupContact? contact, bool synchronizeOrigin)
    {
        float progress = Math.Clamp(_openness.Value, 0, 1);
        int sourceHeight = _openness.IsMoving || !IsCollapsed ? bounds.Height : header;
        float height = header + (bounds.Height - header) * progress;
        float top = bounds.Top + _expandOffset * progress;
        float ghost = Math.Clamp(_ghostProgress.Value, 0, 1);
        float pocket = Math.Clamp(_pocketProgress.Value, 0, 1);
        float depth = Math.Clamp(_depth.Value, -1, 1);
        float cardW = bounds.Width + (Scale(156) - bounds.Width) * ghost;
        float cardH = height + (Scale(88) - height) * ghost;
        float targetGhostLeft = Math.Clamp(_mergePointer.X - cardW / 2f, bounds.Left, Math.Max(bounds.Left, bounds.Right - cardW));
        float targetGhostTop = Math.Clamp(_mergePointer.Y - cardH / 2f, top, Math.Max(top, top + height - cardH));
        float left = bounds.Left + (targetGhostLeft - bounds.Left) * ghost;
        float y = top + (targetGhostTop - top) * ghost;

        int leftEdge = (int)MathF.Floor(Math.Min(bounds.Left, left));
        int rightEdge = (int)MathF.Ceiling(Math.Max(bounds.Right, left + cardW));
        int topEdge = (int)MathF.Floor(Math.Min(top, y));
        float baseBottom = _openness.IsMoving
            ? Math.Max(bounds.Top + header, bounds.Bottom + _expandOffset)
            : top + height;
        int bottomEdge = (int)MathF.Ceiling(Math.Max(baseBottom, y + cardH));
        var canvas = new Win32.Rect(leftEdge, topEdge, rightEdge - leftEdge, bottomEdge - topEdge);
        if (_resizeCanvas is { } reserve)
        {
            canvas = ReserveResizeCanvas(reserve, canvas);
            _resizeCanvas = canvas;
        }
        _compositionFrame ??= new(_window);
        if (_foregroundDirty || _compositionFrame.Header.NeedsRedraw)
            _compositionFrame.Header.Draw(bounds.Width, header, ink => DrawGroupHeader(ink, bounds.Width, header, palette));
        bool drawContent = sourceHeight > header && _visibleMembers.Count > 0;
        if (_foregroundDirty || _foregroundHeight != sourceHeight || (drawContent && _compositionFrame.Content.NeedsRedraw))
        {
            if (drawContent)
            {
                _compositionFrame.Content.Draw(bounds.Width, sourceHeight - header,
                    ink => _grid.Paint(ink, Client, _visibleMembers, Scale, header, _previewItem is null ? _insertBefore : null, _dpi,
                        HasItemPose ? ItemPresentation : null));
            }
            else _compositionFrame.Content.Clear();
            _foregroundHeight = sourceHeight;
            if (_grid.IsAnimating && _animationTimestamp == 0) RequestAnimationFrame();
        }
        _foregroundDirty = false;
        float hover = Math.Clamp(_hover.Value, 0, 1);
        float lift = Math.Clamp(_lift.Value, 0, 1);
        // Keep background/title opacity strictly driven by settings during hover;
        // only elevate them while actively dragging or covering another group.
        float raised = Math.Max(Math.Max(0, depth), 0.38f * lift);
        int bodyAlpha = Math.Max(1, GroupAppearanceSettings.GetBackgroundAlpha(transparency));
        int titleAlpha = Math.Max(1, GroupAppearanceSettings.GetTitleBarAlpha(transparency));
        uint body = MixColor(palette.Body, _light ? 0xD0C8BEu : 0x32302Du, raised);
        uint title = MixColor(palette.Header, _light ? 0xC5BDB3u : 0x2B2926u, raised);
        uint outline = MixColor(palette.Border, 0xA8C7FAu, Math.Max(raised, 0.12f * hover) * 0.55f);
        int outlineAlpha = (int)(210 + 45 * lift);
        float inputRadius = Math.Max(_collapseEnabled ? Scale(4) : 0,
            Scale(GroupAppearanceSettings.GetCornerRadiusDip(_appearance.CornerStyle)));
        float radius = inputRadius + (Scale(24) - inputRadius) * ghost;
        long tickMs = Environment.TickCount64;
        uint bodyColor = GroupCompositionFrame.Argb(body, (int)Math.Round(bodyAlpha + (204 - bodyAlpha) * raised));
        // Include the transformed card in the HWND region. The window procedure
        // still hit-tests against the rounded interaction geometry.
        bool resizing = _resizeCanvas.HasValue;
        float regionLeft = left - canvas.Left;
        float regionTop = resizing ? 0 : y - canvas.Top;
        float regionWidth = cardW;
        float regionHeight = resizing ? canvas.Height : cardH;
        _compositionFrame.Present(canvas, left - canvas.Left, y - canvas.Top, cardW, cardH,
            header, progress, radius, _opacity.Value, bodyColor,
            GroupCompositionFrame.Argb(title, (int)Math.Round(titleAlpha + (204 - titleAlpha) * raised)),
            GroupCompositionFrame.Argb(outline, outlineAlpha),
            ghost, _tab.Value, 1f + pocket,
            regionLeft, regionTop, regionWidth, regionHeight,
            synchronizeOrigin: synchronizeOrigin || (resizing && !MovingWindow));
        _compositionFrame.SetGhostState(ghost, Group.Title, _visibleMembers, _actions.FindVisual, _light, _dpi, cardW, cardH);
        var horizontal = _horizontalGlow.Sample(tickMs);
        var vertical = _verticalGlow.Sample(tickMs);
        bool glowing = horizontal.HasValue || vertical.HasValue || pocket > 0;
        _compositionFrame.SetBreathing(glowing && _actions.ClientAnimationsEnabled);
        _compositionFrame.SetSnapGlow(horizontal, vertical, left, y, cardW, cardH, _dpi, _light);
        _compositionFrame.SetDropFeedback(cue, contact, left, y, cardW, cardH, _dpi, pocket, lift,
            _mergeIncomingCount, _visibleMembers.Count + _mergeIncomingCount, _light);
        UpdateCardGeometry(bounds.Left, top, bounds.Width, height, progress, inputRadius);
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

    private void UpdateCardGeometry(float x, float y, float width, float height, float progress, float radius = 0) =>
        (_cardX, _cardY, _cardWidth, _cardHeight, _cardProgress, _cardRadius) = (x, y, width, height, progress, radius);

    private Win32.Point CardPoint(Win32.Point screen) =>
        new((int)MathF.Floor(screen.X - _cardX), (int)MathF.Floor(screen.Y - _cardY));

    private Win32.Point CardToScreen(Win32.Point client) =>
        new((int)MathF.Round(_cardX + client.X), (int)MathF.Round(_cardY + client.Y));

    private Win32.Point ContentPoint(Win32.Point point) =>
        new((int)MathF.Floor(point.X - (_compositionFrame?.ContentOffset.X ?? 0)), point.Y);

    private Win32.Rect ContentRectToScreen(Win32.Rect rect) =>
        new((int)MathF.Round(_cardX + rect.Left + (_compositionFrame?.ContentOffset.X ?? 0)),
            (int)MathF.Round(_cardY + rect.Top), rect.Width, rect.Height);

    private void DrawGroupHeader(CompositionInk ink, int width, int header, GroupPalette palette)
    {
        uint foreground = palette.Text;
        if (Tabs.Count > 1) DrawTabs(ink, width, header, palette);
        else
            DrawLabel(ink, Group.Title, GroupTitleBounds(width, header), TitleFontDip, TitleFontWeight, foreground);
        int controls = CollapseControlsWidth(width);
        if (controls == 0) return;
        var badge = new Win32.Rect(width - controls, (header - Scale(20)) / 2,
            Scale(width < Scale(140) ? 24 : 40), Scale(20));
        ink.Fill(badge, GroupCompositionFrame.Argb(MixColor(palette.Header, palette.Border, 0.52f)), Scale(10));
        DrawLabel(ink, _visibleMembers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            badge, 11, 500, palette.SecondaryText, centered: true);
    }

    private Win32.Rect GroupTitleBounds(int width, int header)
    {
        int padding = Scale(width < Scale(140) ? 8 : 12);
        return new(padding, 0, Math.Max(0, width - CollapseControlsWidth(width) - 2 * padding), header);
    }

    private bool IsGroupTitleName(Win32.Point point)
    {
        var title = GroupTitleBounds(Client.Width, HeaderHeight);
        if (point.X < title.Left || point.X >= title.Right || title.Height <= 0) return false;
        int width = CompositionInk.MeasureLabelWidth(Group.Title, title, Scale(TitleFontDip), TitleFontWeight);
        return point.X < title.Left + width;
    }
}
