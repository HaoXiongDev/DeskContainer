using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Composition;

namespace DeskContainer.App;

internal sealed class DockIsland : IDisposable
{
    private readonly DesktopSurfaceWindow _window;
    private readonly LiquidGlassBackdropWindow? _backdrop;
    private readonly CompositionCanvas _plate = new();
    private readonly ContainerVisual _hoverLayer;
    private readonly ContainerVisual _iconLayer;
    private readonly List<CompositionCanvas> _hoverPlates = [];
    private readonly List<CompositionCanvas> _icons = [];
    private readonly List<float> _iconBaseLefts = [];
    private readonly List<DockSpring> _hoverSprings = [];
    private readonly List<DockSpring> _scaleSprings = [];
    private readonly DesktopToolTip _tooltip;
    private readonly Action<int> _click;
    private readonly Action _menu;
    private readonly float _scale;
    private readonly bool _animations = DesktopAppearance.ClientAnimationsEnabled;
    private readonly DockSlideMotion _slide = new(0d);
    private LayoutRect _rect;
    private string[] _labels = [];
    private DockKind _kind;
    private int _hover = -1;
    private int _pressed = -1;
    private bool _visible;
    private bool _expanded;
    private bool _light;
    private int _lastOffsetY = -1;
    private int _lastVisibleHeight = -1;
    private long _lastReveal;
    private long _lastFrame;
    private const uint HoverTimer = 1;
    private const uint RevealTimer = 2;
    private const float NativeCornerRadiusDip = 8f; // Matches Windows 11 DWMWCP_ROUND
    private const int SlideExtraDip = 0;

    private enum DockKind { Start, Apps, Status }

    internal nint Handle => _window.Handle;
    internal bool IsExpanded => _expanded;
    internal bool IsSliding => _slide.IsMoving;

    internal DockIsland(string name, uint dpi, Action<int> click, Action menu, Action<Exception> failure)
    {
        _scale = dpi / 96f;
        _click = click;
        _menu = menu;
        _window = new("DeskContainer · " + name, 0x08000088, new(0, 0, 1, 1), 0, Message, failure);
        _backdrop = LiquidGlassBackdropWindow.TryCreate(failure,
            error => AppLog.Write("WARN", "无法启用原生任务栏毛玻璃效果，将使用磨砂回退层。", error));
        var compositor = _window.Surface.Compositor;
        _plate.Attach(_window.Surface);
        _hoverLayer = compositor.CreateContainerVisual();
        _window.Surface.Children.InsertAtTop(_hoverLayer);
        _iconLayer = compositor.CreateContainerVisual();
        _window.Surface.Children.InsertAtTop(_iconLayer);
        _tooltip = new(_window.Handle);
    }

    private int Px(int value) => (int)Math.Round(value * _scale);
    private float Pxf(float value) => value * _scale;
    private static uint Ink(bool light) => light ? 0xFF141820 : 0xFFF5F8FF;
    private static uint HoverFill(bool light) => light ? 0x10000000u : 0x14FFFFFFu; // rgba(255,255,255,0.08) dark

    private void Arrange(DockKind kind, LayoutRect rect, string[] labels, bool light, Action<CompositionInk> paint)
    {
        _kind = kind;
        _labels = labels;
        _light = light;
        float radius = Pxf(NativeCornerRadiusDip);
        _backdrop?.ApplyTheme(light);
        if (_rect != rect)
        {
            _rect = rect;
            _lastOffsetY = -1;
            _lastVisibleHeight = -1;
            _window.EnsureCompositionSize(rect.Width, rect.Height);
            Position();
        }
        bool hasGlass = _backdrop is not null;
        float borderThickness = MathF.Max(1f, _scale);
        _plate.Draw(rect.Width, rect.Height, ink =>
        {
            if (!hasGlass)
            {
                // Opaque-ish fallback only when transparency is disabled or Acrylic unavailable.
                uint fallback = light ? 0xE6F3F3F3u : 0xE6202020u;
                ink.FillRoundedF(0.5f, 0.5f, rect.Width - 1f, rect.Height - 1f, radius, fallback);
            }
            // Subtle top inner sheen matching native Windows 11 taskbar edge.
            ink.Stroke(1f, 1f, rect.Width - 2f, rect.Height - 2f,
                MathF.Max(0f, radius - 1f), borderThickness, light ? 0x66FFFFFFu : 0x12FFFFFFu);
            paint(ink);
            // Crisp 1px outer glass rim aligned to DWMWCP_ROUND.
            ink.Stroke(0.5f, 0.5f, rect.Width - 1f, rect.Height - 1f, radius,
                borderThickness, light ? 0x1F000000u : 0x1FFFFFFFu);
        });
    }

    private void Position()
    {
        if (_rect.Width <= 0 || _rect.Height <= 0) return;
        ApplyWindowPlacement((float)_slide.Value);
    }

    private void ApplyWindowPlacement(float progress)
    {
        if (_rect.Width <= 0 || _rect.Height <= 0) return;
        int travel = _rect.Height + Px(SlideExtraDip);
        int offsetY = Math.Max(0, (int)MathF.Round((1f - Math.Clamp(progress, 0f, 1f)) * travel));
        int visibleHeight = Math.Clamp(_rect.Height - offsetY, 0, _rect.Height);
        int top = _rect.Top + offsetY;
        bool shouldShow = _visible && visibleHeight > 0;

        if (!shouldShow)
        {
            if (_lastVisibleHeight != 0)
            {
                Win32.ShowWindow(_window.Handle, 0);
                _backdrop?.Hide();
                _lastVisibleHeight = 0;
                _lastOffsetY = offsetY;
            }
            return;
        }

        if (_lastVisibleHeight != visibleHeight)
        {
            // Clip vertically at screen.Bottom so a retreating dock on an upper monitor never pokes below.
            if (visibleHeight >= _rect.Height)
            {
                int diameter = Px((int)(NativeCornerRadiusDip * 2));
                nint region = Win32.CreateRoundRectRgn(0, 0, _rect.Width + 1, _rect.Height + 1, diameter, diameter);
                if (region == 0 || Win32.SetWindowRgn(_window.Handle, region, 1) == 0)
                {
                    if (region != 0) Win32.DeleteObject(region);
                    throw new InvalidOperationException("无法设置任务栏区域。");
                }
            }
            else
            {
                nint region = Win32.CreateRectRgn(0, 0, _rect.Width, visibleHeight);
                if (region != 0 && Win32.SetWindowRgn(_window.Handle, region, 1) == 0) Win32.DeleteObject(region);
            }
            _backdrop?.SetClipHeight(_rect.Width, visibleHeight, _rect.Height);
            _lastVisibleHeight = visibleHeight;
        }

        if (_lastOffsetY != offsetY || Win32.IsWindowVisible(_window.Handle) == 0)
        {
            const uint flags = 0x0050u; // SWP_NOACTIVATE | SWP_SHOWWINDOW
            nint defer = _backdrop is not null ? Win32.BeginDeferWindowPos(2) : 0;
            if (defer != 0 && _backdrop is not null)
            {
                defer = Win32.DeferWindowPos(defer, _window.Handle, -1, _rect.Left, top, _rect.Width, _rect.Height, flags);
                if (defer != 0)
                    defer = Win32.DeferWindowPos(defer, _backdrop.Handle, _window.Handle, _rect.Left, top, _rect.Width, visibleHeight, flags);
                if (defer != 0 && Win32.EndDeferWindowPos(defer) != 0)
                {
                    _backdrop.MarkVisible(true);
                    _lastOffsetY = offsetY;
                    return;
                }
            }
            if (Win32.SetWindowPos(_window.Handle, -1, _rect.Left, top, _rect.Width, _rect.Height, flags) == 0)
                throw new InvalidOperationException("无法定位任务栏窗口。");
            _backdrop?.ShowBelow(_window.Handle, new(_rect.Left, top, _rect.Width, visibleHeight));
            _lastOffsetY = offsetY;
        }
    }

    internal void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;
        if (!expanded)
        {
            _hover = _pressed = -1;
            _tooltip.Hide();
            Animate();
        }
        if (!_animations)
        {
            _slide.SetImmediate(expanded ? 1d : 0d);
            Present(expanded ? 1f : 0f);
            return;
        }
        _slide.Retarget(expanded ? 1d : 0d);
        _lastReveal = Environment.TickCount64;
        if (Win32.SetTimer(Handle, RevealTimer, 15, 0) == 0)
        {
            _slide.SetImmediate(expanded ? 1d : 0d);
            Present(expanded ? 1f : 0f);
        }
        else Reveal();
    }

    private void Reveal()
    {
        long now = Environment.TickCount64;
        double seconds = Math.Clamp((now - _lastReveal) / 1000d, .001, .04);
        _lastReveal = now;
        if (!_slide.Step(seconds)) Win32.KillTimer(Handle, RevealTimer);
        Present((float)_slide.Value);
    }

    private void Present(float progress)
    {
        float clamped = Math.Clamp(progress, 0f, 1f);
        var surface = _window.Surface;
        surface.CenterPoint = new(_rect.Width / 2f, _rect.Height / 2f, 0);
        // Content fades slightly faster than slide so icons never look clipped harshly on entry.
        surface.Opacity = Math.Clamp(clamped * 1.15f, 0f, 1f);
        surface.Scale = new(1f, 1f, 1f);
        surface.Offset = new(0f, 0f, 0f);
        if (!_expanded && !_slide.IsMoving && clamped <= 0.001f)
        {
            _visible = false;
            ApplyWindowPlacement(0f);
            return;
        }
        if (_expanded && !_visible) _visible = true;
        ApplyWindowPlacement(clamped);
    }

    internal void Start(LayoutRect rect, bool light)
    {
        bool rebuildHover = _rect != rect || _kind != DockKind.Start || _light != light || _hoverPlates.Count != 2;
        Arrange(DockKind.Start, rect, ["开始", "搜索"], light, ink =>
        {
            float tile = Pxf(9f);
            float tileGap = Pxf(2f);
            float logoSize = tile * 2 + tileGap;
            float logoLeft = Pxf(26f) - logoSize / 2f;
            float logoTop = (rect.Height - logoSize) / 2f;
            for (int i = 0; i < 4; i++)
                ink.FillRoundedF(
                    logoLeft + (i % 2) * (tile + tileGap),
                    logoTop + (i / 2) * (tile + tileGap),
                    tile, tile, Pxf(1.2f),
                    i < 2 ? 0xFF2CB5FFu : 0xFF0078E7u);

            float searchCenterX = Pxf(70f);
            float searchCenterY = rect.Height / 2f;
            float ringSize = Pxf(13.5f);
            float ringX = searchCenterX - Pxf(8f);
            float ringY = searchCenterY - Pxf(8f);
            float stroke = Pxf(1.8f);
            ink.Stroke(ringX, ringY, ringSize, ringSize, ringSize / 2f, stroke, Ink(light));
            ink.Line(
                new(ringX + ringSize - Pxf(1.8f), ringY + ringSize - Pxf(1.8f)),
                new(ringX + ringSize + Pxf(3.6f), ringY + ringSize + Pxf(3.6f)),
                stroke, Ink(light), roundCap: true);
        });
        if (rebuildHover)
        {
            ClearIcons();
            AddHoverPlate(Px(8), Px(4), Px(36), Px(40), Pxf(6f), light);
            AddHoverPlate(Px(52), Px(4), Px(36), Px(40), Pxf(6f), light);
        }
    }

    internal void Status(LayoutRect rect, bool light, DateTime now)
    {
        bool rebuildHover = _rect != rect || _kind != DockKind.Status || _light != light || _hoverPlates.Count != 3;
        bool hasBattery = TaskbarShell.TryGetBatteryStatus(out int batteryPercent, out bool charging);
        Arrange(DockKind.Status, rect, ["DeskContainer 菜单", "快速设置", "通知与日历"], light, ink =>
        {
            uint color = Ink(light);
            uint muted = light ? 0xC8141820u : 0xC8F5F8FFu;
            uint divider = light ? 0x26000000u : 0x2EFFFFFFu;

            ink.DrawText("\uE70E", new(Px(6), 0, Px(26), rect.Height), Pxf(11f), 400, muted,
                true, true, family: "Segoe Fluent Icons");
            ink.DrawText("\uE701", new(Px(36), 0, Px(24), rect.Height), Pxf(14f), 400, color,
                true, true, family: "Segoe Fluent Icons");
            ink.DrawText("\uE767", new(Px(61), 0, Px(24), rect.Height), Pxf(14f), 400, color,
                true, true, family: "Segoe Fluent Icons");
            DrawBattery(ink, Pxf(89f), (rect.Height - Pxf(10f)) / 2f, batteryPercent, charging, hasBattery, light);
            float divX = Pxf(122.5f);
            ink.Line(new(divX, Pxf(12f)), new(divX, rect.Height - Pxf(12f)), MathF.Max(1f, _scale), divider);
            int textRight = rect.Width - Px(12);
            int textLeft = Px(128);
            int textWidth = Math.Max(1, textRight - textLeft);
            ink.DrawText(now.ToString("HH:mm"), new(textLeft, Px(7), textWidth, Px(17)),
                Pxf(12f), 600, color, false, true, rightAligned: true);
            ink.DrawText(now.ToString("yyyy/MM/dd"), new(textLeft, Px(24), textWidth, Px(16)),
                Pxf(10.5f), 400, muted, false, true, rightAligned: true);
        });
        if (rebuildHover)
        {
            ClearIcons();
            AddHoverPlate(Px(6), Px(4), Px(26), Px(40), Pxf(6f), light);
            AddHoverPlate(Px(34), Px(4), Px(84), Px(40), Pxf(6f), light);
            AddHoverPlate(Px(127), Px(4), Px(79), Px(40), Pxf(6f), light);
        }
    }

    private void DrawBattery(CompositionInk ink, float x, float y, int percent, bool charging, bool hasBattery, bool light)
    {
        float bodyW = Pxf(19f);
        float bodyH = Pxf(10f);
        float stroke = MathF.Max(1f, Pxf(1.1f));
        uint outline = light ? 0x99141820u : 0xB3FFFFFFu;
        uint fillColor = !hasBattery || charging
            ? (light ? 0xFF16A34Au : 0xFF4ADE80u)
            : percent <= 10
                ? 0xFFEF4444u
                : percent <= 20
                    ? 0xFFF59E0Bu
                    : (light ? 0xFF16A34Au : 0xFF4ADE80u);

        ink.Stroke(x, y, bodyW, bodyH, Pxf(2.5f), stroke, outline);
        ink.FillRoundedF(x + bodyW + Pxf(1.2f), y + (bodyH - Pxf(4f)) / 2f,
            Pxf(1.8f), Pxf(4f), Pxf(0.9f), outline);

        float pad = Pxf(2f);
        float maxFillW = MathF.Max(1f, bodyW - pad * 2f);
        float ratio = hasBattery ? Math.Clamp(percent / 100f, 0.08f, 1f) : 1f;
        ink.FillRoundedF(x + pad, y + pad, maxFillW * ratio, MathF.Max(1f, bodyH - pad * 2f),
            Pxf(1.2f), fillColor);
    }

    internal void Apps(DockLayout layout, IReadOnlyList<DockEntry> entries, nint active, bool light)
    {
        int count = Math.Min(layout.Capacity, entries.Count);
        int left = (layout.Apps.Width - count * layout.Slot) / 2;
        bool overflow = entries.Count > count;
        ClearIcons();
        var labels = entries.Take(count).Select(e => e.Title).ToArray();
        if (overflow) labels[^1] = "所有窗口";
        Arrange(DockKind.Apps, layout.Apps, labels, light, ink =>
        {
            for (int i = 0; i < count; i++)
            {
                float center = left + i * layout.Slot + layout.Slot / 2f;
                if (overflow && i == count - 1)
                {
                    ink.DrawText("•••", new((int)MathF.Round(center - Pxf(19f)), 0, Px(38), _rect.Height),
                        Pxf(14f), 600, Ink(light), true, true);
                    break;
                }
                var item = entries[i];
                if (item.Window == 0) continue;
                bool selected = item.Window == active;
                if (selected)
                {
                    ink.FillRoundedF(center - Pxf(19f), Pxf(4f), Pxf(38f), Pxf(40f), Pxf(6f),
                        light ? 0x26000000u : 0x1AFFFFFFu);
                }
                uint indicator = light ? 0xBF1E293Bu : 0xBFFFFFFFu;
                if (selected)
                    ink.FillRoundedF(center - Pxf(6f), Pxf(39f), Pxf(12f), Pxf(3f), Pxf(1.5f), indicator);
                else
                    ink.DrawCircle(center, Pxf(40.5f), Pxf(1.75f), indicator);
            }
        });
        int iconSize = Px(DockLayout.IconSizeDip);
        int iconTop = Px(9);
        int plateWidth = Px(38);
        int plateHeight = Px(40);
        int plateTop = Px(4);
        for (int i = 0; i < count - (overflow ? 1 : 0); i++)
        {
            var item = entries[i];
            float slotLeft = left + layout.Slot * i;
            AddHoverPlate((int)MathF.Round(slotLeft + (layout.Slot - plateWidth) / 2f),
                plateTop, plateWidth, plateHeight, Pxf(6f), light);

            var icon = new CompositionCanvas();
            _icons.Add(icon);
            _scaleSprings.Add(new());
            icon.Attach(_iconLayer);
            icon.Draw(iconSize, iconSize, ink =>
            {
                if (item.Icon is { IsInvalid: false } image) ink.DrawIcon(image, new(0, 0, iconSize, iconSize));
                else ink.DrawText(item.Symbol, new(0, 0, iconSize, iconSize), Pxf(20f), 400, Ink(light),
                    true, true, family: "Segoe Fluent Icons");
            });
            float iconLeft = slotLeft + (layout.Slot - iconSize) / 2f;
            _iconBaseLefts.Add(iconLeft);
            icon.Visual.CenterPoint = new(iconSize / 2f, iconSize / 2f, 0);
            icon.Visual.Offset = new(iconLeft, iconTop, 0);
        }
    }

    private void AddHoverPlate(int x, int y, int width, int height, float radius, bool light)
    {
        var plate = new CompositionCanvas();
        plate.Attach(_hoverLayer);
        uint color = HoverFill(light);
        plate.Draw(width, height, ink => ink.FillRoundedF(0, 0, width, height, radius, color));
        plate.Visual.Offset = new(x, y, 0);
        plate.Visual.Opacity = 0f;
        _hoverPlates.Add(plate);
        _hoverSprings.Add(new());
    }

    private int Hit(int x) => _kind switch
    {
        DockKind.Start => x < Px(48) ? 0 : 1,
        DockKind.Status => x < Px(34) ? 0 : x < Px(122) ? 1 : 2,
        _ => DockLayout.SlotIndex(x, _rect.Width, Px(DockLayout.SlotDip), _labels.Length),
    };

    private void StartAnimation()
    {
        if (!_animations)
        {
            ApplyImmediate();
            return;
        }
        _lastFrame = Environment.TickCount64;
        Win32.SetTimer(_window.Handle, HoverTimer, 15, 0);
    }

    private void ApplyImmediate()
    {
        for (int i = 0; i < _hoverPlates.Count; i++)
            _hoverPlates[i].Visual.Opacity = i == _hover ? 1f : 0f;
        float baseTop = Pxf(9f);
        for (int i = 0; i < _icons.Count; i++)
        {
            float scale = i == _pressed ? 0.94f : i == _hover ? 1.08f : 1f;
            float lift = i == _hover && i != _pressed ? -Pxf(3f) : 0f;
            _icons[i].Visual.Scale = new(scale, scale, 1);
            _icons[i].Visual.Offset = new(_iconBaseLefts[i], baseTop + lift, 0);
        }
    }

    private void Animate()
    {
        long now = Environment.TickCount64;
        double delta = Math.Clamp((now - _lastFrame) / 1000d, .001, .04);
        _lastFrame = now;
        bool moving = false;
        for (int i = 0; i < _hoverSprings.Count; i++)
        {
            var spring = _hoverSprings[i];
            double target = i == _hover ? 1d : 0d;
            moving |= spring.Step(target, delta);
            _hoverPlates[i].Visual.Opacity = Math.Clamp((float)spring.Value, 0f, 1f);
        }
        float baseTop = Pxf(9f);
        for (int i = 0; i < _scaleSprings.Count; i++)
        {
            var spring = _scaleSprings[i];
            double target = i == _pressed ? -0.75d : i == _hover ? 1d : 0d;
            moving |= spring.Step(target, delta);
            float v = (float)spring.Value;
            float scale = 1f + v * 0.08f;
            float lift = -Pxf(3f) * Math.Max(0f, v);
            _icons[i].Visual.Scale = new(scale, scale, 1);
            _icons[i].Visual.Offset = new(_iconBaseLefts[i], baseTop + lift, 0);
        }
        if (!moving) Win32.KillTimer(_window.Handle, HoverTimer);
    }

    private nint? Message(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x21: return 3;
            case 0x113 when wp == RevealTimer: Reveal(); return 0;
            case 0x113: Animate(); return 0;
            case 0x205: _menu(); return 0;
            case 0x201:
                _pressed = Hit((short)lp);
                StartAnimation();
                return 0;
            case 0x202:
                int hit = Hit((short)lp);
                if (hit >= 0 && _pressed == hit) _click(hit);
                _pressed = -1;
                StartAnimation();
                return 0;
            case 0x200:
            case 0x2A3:
                int index = message == 0x200 ? Hit((short)lp) : -1;
                if (_hover == index && message == 0x200) return 0;
                _hover = index;
                if (message == 0x2A3) _pressed = -1;
                _tooltip.Hide();
                if (index >= 0 && index < _labels.Length && Win32.GetCursorPos(out var cursor) != 0)
                {
                    var monitor = DesktopCoordinates.GetMonitorAtPoint(cursor);
                    if (monitor is not null) _tooltip.Show(_labels[index], new(cursor.X, _rect.Top - Px(42)), monitor.Bounds, monitor.Dpi);
                }
                StartAnimation();
                return 0;
        }
        return null;
    }

    private void ClearIcons()
    {
        foreach (var icon in _icons) icon.Dispose();
        foreach (var plate in _hoverPlates) plate.Dispose();
        _icons.Clear();
        _iconBaseLefts.Clear();
        _hoverPlates.Clear();
        _hoverSprings.Clear();
        _scaleSprings.Clear();
        _hover = _pressed = -1;
        _tooltip.Hide();
    }

    public void Dispose()
    {
        Win32.KillTimer(Handle, RevealTimer);
        Win32.KillTimer(_window.Handle, HoverTimer);
        ClearIcons();
        _tooltip.Dispose();
        _backdrop?.Dispose();
        _plate.Dispose();
        _window.Dispose();
    }
}
