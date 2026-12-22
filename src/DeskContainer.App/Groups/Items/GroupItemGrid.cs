using System.Numerics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// Paint and hit testing use the same client rectangles, independent of screen position.
internal sealed class GroupItemGrid(Func<string, DesktopItemVisual?> findVisual, GroupItemGrid.Metrics metrics,
    Func<string, bool>? isCut = null)
{
    private float _offset, _target;
    private Vector2 _fade, _fadeTarget;
    private bool _hasViewport;
    public bool IsAnimating => IsScrolling || _fade != _fadeTarget;
    public bool IsScrolling => _offset != _target;
    internal int Offset => (int)MathF.Round(_offset);
    private readonly Dictionary<string, int> _applicationHeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly DesktopSelectionTheme _selectionTheme = new();
    public string? Selected { get; private set; }
    public Metrics Layout { get; set; } = metrics;

    internal readonly record struct Metrics(GroupGridLayout Geometry, DesktopIconFont Font)
    {
        public static Metrics Create(double sizeDip, uint dpi, DesktopIconFont font) =>
            new(GroupGridLayout.Create(sizeDip, dpi, font.LineHeight), font);
    }

    public void Select(string? name) => Selected = name;
    public void UpdateSelectionTheme() => _selectionTheme.Invalidate();

    public void Reset()
    {
        _offset = _target = 0;
        _fade = _fadeTarget = default;
        _hasViewport = false;
        _applicationHeights.Clear();
    }

    public Win32.Point Fit(int count, Win32.Rect client, Win32.Rect workArea, Func<int, int> scale) =>
        Layout.Geometry.Fit(count, client.ToLayout(), workArea.ToLayout(), scale).ToWin32();

    internal GroupGridViewport Viewport(Win32.Rect client, int count, Func<int, int> scale) =>
        Layout.Geometry.Viewport(count, client.ToLayout(), Offset, scale);

    public string? Hit(Win32.Point point, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale)
    {
        int index = Viewport(client, members.Count, scale).Hit(point.ToLayout());
        return index < 0 ? null : members[index];
    }

    public Win32.Rect CellAt(Win32.Point point, Win32.Rect client, int count, Func<int, int> scale)
    {
        var viewport = Viewport(client, count, scale);
        int index = viewport.Hit(point.ToLayout());
        return index < 0 ? default : viewport.CellBounds(index).ToWin32();
    }

    internal Win32.Rect Reveal(GroupGridViewport viewport, int index)
    {
        var cell = viewport.CellBounds(index);
        int delta = Math.Min(cell.Top - viewport.Clip.Top, Math.Max(0, cell.Bottom - viewport.Clip.Bottom));
        _offset = _target = Math.Clamp(viewport.Offset + delta, 0, viewport.MaxOffset);
        return (viewport with { Offset = Offset }).CellBounds(index).ToWin32();
    }

    public void Scroll(int wheelDelta, Win32.Rect client, int count, Func<int, int> scale)
    {
        var viewport = Viewport(client, count, scale);
        ClampScroll(viewport.MaxOffset);
        float distance = -wheelDelta / 120f * scale(48);
        // Reversing direction cancels any distance still queued in the old direction.
        if (distance * (_target - _offset) < 0) _target = _offset;
        _target = Math.Clamp(_target + distance, 0, viewport.MaxOffset);
    }

    public bool AdvanceScroll(float seconds)
    {
        if (!IsAnimating) return false;
        int previous = Offset;
        float dt = Math.Max(0, seconds);
        _offset += (_target - _offset) * (1 - MathF.Exp(-32 * dt));
        if (MathF.Abs(_target - _offset) < 0.1f) _offset = _target;

        // Track clicks and resizes can cross an edge in a single frame.
        bool fading = _fade != _fadeTarget;
        if (fading)
        {
            _fade = Vector2.Lerp(_fade, _fadeTarget, 1 - MathF.Exp(-45 * dt));
            if (Vector2.DistanceSquared(_fade, _fadeTarget) < 0.000016f) _fade = _fadeTarget;
        }
        return Offset != previous || fading;
    }

    private void ClampScroll(int limit)
    {
        _offset = Math.Clamp(_offset, 0, limit);
        _target = Math.Clamp(_target, 0, limit);
    }

    public void StopScroll() => _target = _offset;

    public bool TryScrollTo(Win32.Point point, Win32.Rect client, int count, Func<int, int> scale)
    {
        var viewport = Viewport(client, count, scale);
        if (viewport.ScrollOffsetAt(point.ToLayout()) is not { } offset) return false;
        _offset = _target = offset;
        return true;
    }

    internal static float EdgeFade(int distance, int limit)
    {
        if (limit <= 0 || distance <= 0) return 0;
        float t = Math.Min(1, distance / (float)Math.Min(limit, 12));
        return t * t * (3 - 2 * t);
    }

    internal readonly record struct ItemPose(float Scale, Vector2 Offset, float Opacity, uint Highlight);

    public void Paint(CompositionInk ink, Win32.Rect client, IReadOnlyList<string> members, Func<int, int> scale,
        int header, string? insertBefore, uint dpi,
        Func<string, ItemPose>? itemAnimator = null)
    {
        var viewport = Viewport(client, members.Count, scale);
        ClampScroll(viewport.MaxOffset);
        var clip = viewport.Clip.ToWin32();
        clip.Top -= header;
        clip.Bottom -= header;
        _fadeTarget = new(EdgeFade(viewport.Offset, viewport.MaxOffset),
            EdgeFade(viewport.MaxOffset - viewport.Offset, viewport.MaxOffset));
        if (!_hasViewport) _fade = _fadeTarget;
        _hasViewport = true;
        ink.DrawClipped(clip, _fade.X, _fade.Y,
            () => PaintRows(ink, viewport, members, scale, header, insertBefore, dpi, itemAnimator));

        if (viewport.Thumb(scale) is { } thumb)
            ink.Fill(new(thumb.Left, thumb.Top - header, thumb.Width, thumb.Height), 0xFF909192, scale(1));
    }

    internal (string? Application, string? Before) DropAt(Win32.Point point, Win32.Rect client,
        IReadOnlyList<string> members, Func<int, int> scale)
    {
        var viewport = Viewport(client, members.Count, scale);
        int index = viewport.Hit(point.ToLayout());
        if (index < 0) return default;
        string name = members[index];
        var cell = viewport.CellBounds(index);
        if (!_applicationHeights.TryGetValue(name, out int height) || point.Y >= cell.Top + height)
            return (null, name);

        // Reserve both sides for insertion, keeping the full selection height.
        int inset = (int)MathF.Round(cell.Width * 0.15f);
        if (point.X < cell.Left + inset) return (null, name);
        if (point.X >= cell.Right - inset)
            return (null, index + 1 < members.Count ? members[index + 1] : null);
        return (name, name);
    }

    private void PaintRows(CompositionInk ink, GroupGridViewport viewport, IReadOnlyList<string> members,
        Func<int, int> scale, int header, string? insertBefore, uint dpi,
        Func<string, ItemPose>? itemAnimator)
    {
        _applicationHeights.Clear();
        for (int index = viewport.FirstIndex; index < viewport.EndIndex; index++)
        {
            string name = members[index];
            var cell = viewport.CellBounds(index).ToWin32();
            cell.Top -= header;
            cell.Bottom -= header;
            var anim = itemAnimator?.Invoke(name);
            if (anim is { } pose)
                cell = new(cell.Left + (int)MathF.Round(pose.Offset.X), cell.Top + (int)MathF.Round(pose.Offset.Y),
                    cell.Width, cell.Height);
            if (anim is { Opacity: 0 })
            {
                ink.Fill(new(cell.Left, cell.Top + scale(3), scale(2), cell.Height - scale(6)), 0xFF2978DC);
                continue;
            }
            bool selected = string.Equals(name, Selected, StringComparison.OrdinalIgnoreCase);
            bool candidate = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            var area = PaintIcon(ink, cell, Layout, scale, name, findVisual(name),
                measureHitArea: candidate,
                opacity: (anim?.Opacity ?? 1f) * (isCut?.Invoke(name) == true ? 0.5f : 1f),
                highlight: anim?.Highlight ?? 0u,
                selection: selected ? (_selectionTheme, dpi) : null,
                iconScale: anim?.Scale ?? 1f);
            // Keep the target stable while the icon scales or the reorder preview moves.
            if (candidate) _applicationHeights[name] = area.SelectionHeight;
            if (string.Equals(name, insertBefore, StringComparison.OrdinalIgnoreCase))
                ink.Fill(new(cell.Left, cell.Top + scale(3), scale(2), cell.Height - scale(6)), 0xFF2978DC);
        }
    }

    internal const int CaptionSidePaddingDip = 3;

    internal readonly record struct IconLayoutStyle(int TopOffset, int CaptionOffset, int CaptionSidePadding, int BottomPadding)
    {
        // Matches Explorer SysListView32 (LVS_ICON) measured across 96/120/144/192 DPI:
        // icon top = 2 px, icon-to-caption gap = 4 px (caption top = size + 6 px), full cell caption width.
        public static IconLayoutStyle Desktop { get; } = new(2, 6, 0, 2);

        public static IconLayoutStyle ForGroup(Func<int, int> scale) =>
            new(scale(2), scale(4), scale(CaptionSidePaddingDip), scale(3));
    }

    internal readonly record struct IconHitArea(LayoutRect Icon, LayoutRect Caption)
    {
        public int SelectionHeight { get; init; }
        public bool Contains(GridPoint point) => Icon.Contains(point) || Caption.Contains(point);
    }

    internal static IconHitArea PaintIcon(CompositionInk ink, Win32.Rect cell, Metrics metrics, Func<int, int> scale,
        string name, DesktopItemVisual? visual, float opacity = 1, int labelLines = 2, uint highlight = 0,
        bool measureHitArea = false, (DesktopSelectionTheme Theme, uint Dpi)? selection = null, float iconScale = 1f,
        IconLayoutStyle? layoutStyle = null)
    {
        var style = layoutStyle ?? IconLayoutStyle.ForGroup(scale);
        int size = metrics.Geometry.IconSize;
        string label = visual?.DisplayName ?? Path.GetFileName(name);
        var text = new Win32.Rect(cell.Left + style.CaptionSidePadding, cell.Top + size + style.CaptionOffset,
            Math.Max(0, cell.Width - 2 * style.CaptionSidePadding), labelLines * metrics.Font.LineHeight);
        var caption = measureHitArea || selection is not null || highlight != 0
            ? ink.MeasureIconCaption(label, text, metrics.Font) : default;
        int bottom = Math.Min(cell.Bottom, text.Top + caption.Height + style.BottomPadding);
        var bounds = new Win32.Rect(cell.Left, cell.Top, cell.Width, bottom - cell.Top);
        uint foreground = selection is { } native ? native.Theme.Draw(ink, bounds, native.Dpi) : 0xFFFFFFFF;
        if (highlight != 0) ink.Fill(bounds, highlight, scale(3));
        var icon = IconBounds(cell, size, style.TopOffset);
        if (MathF.Abs(iconScale - 1f) > 0.01f)
        {
            int scaledSize = Math.Max(1, (int)MathF.Round(icon.Width * iconScale));
            icon = new(icon.Left + (icon.Width - scaledSize) / 2, icon.Top + (icon.Height - scaledSize) / 2, scaledSize, scaledSize);
        }
        if (visual is not null)
            ink.DrawIcon(visual, icon, opacity);
        else
            ink.DrawText("·", new(cell.Left, cell.Top, cell.Width, size), scale(12), 400, 0xFFFFFFFF, centered: true);
        uint textColor = opacity < 0.99f
            ? (uint)Math.Clamp((int)MathF.Round(opacity * 255f), 0, 255) << 24 | (foreground & 0x00FFFFFF)
            : foreground;
        ink.DrawText(label, text, metrics.Font.PixelSize, metrics.Font.Weight, textColor,
            centered: true, wrap: true, shadow: scale(1), family: metrics.Font.Family, lineHeight: metrics.Font.LineHeight);
        return measureHitArea ? new(icon.ToLayout(), caption.ToLayout()) { SelectionHeight = bounds.Height } : default;
    }

    public static Win32.Rect IconBounds(Win32.Rect cell, int size, Func<int, int> scale) =>
        IconBounds(cell, size, scale(2));

    public static Win32.Rect IconBounds(Win32.Rect cell, int size, int topOffset) =>
        new(cell.Left + (cell.Width - size) / 2, cell.Top + topOffset, size, size);
}
