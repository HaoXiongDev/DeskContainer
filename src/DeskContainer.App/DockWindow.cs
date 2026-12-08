using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockWindow : IDisposable
{
    private const uint Popup = 0x80000000;
    private const uint NoActivateTool = 0x08000088;
    private const uint Layered = 0x00080000;
    private const uint NoRedirectionBitmap = 0x00200000;
    private const nuint FrameTimer = 1, HideTimer = 2, LabelTimer = 3;

    private readonly NativeWindow _window;
    private readonly DockAssets _assets;
    private readonly DockCanvas _canvas = new();
    private readonly Action _openSettings;
    private readonly Action<string, Exception> _report;
    private readonly FileDropTarget? _dropTarget;
    private readonly List<DockTile> _tiles = [];
    private readonly DockSpring _slide = new(), _plateWidth = new();
    private NativeWindow? _glassWindow;
    private DockComposition.Surface? _glass;
    private DockSettings _settings = new();
    private Win32.Rect _glassBounds, _workArea, _monitor;
    private Win32.Point _origin;
    private uint _dpi = 96;
    private int _width, _height, _anchor, _iconSize, _slot;
    private bool _animate, _light, _highContrast, _transparent, _shown, _hidden, _disposed;
    private bool _running, _tracking, _dropHover, _menuOpen, _pointerOnDock;
    private long _lastFrame, _hideAt;
    private double _hoverX = double.NaN;
    private DockTile? _hover, _label;
    private bool _resetLayout;

    public DockWindow(ShellDispatcher shell, DockComposition? composition, Action openSettings,
        Action<string, Exception> report)
    {
        _assets = new DockAssets(shell);
        _openSettings = openSettings;
        _report = report;
        _window = new NativeWindow("DeskContainer Dock", Popup, NoActivateTool | Layered, default, 0, Procedure);
        if (composition is not null) CreateGlass(composition);
        try
        {
            _dropTarget = new FileDropTarget(Handle, () => !_disposed && _press is null &&
                _tiles.Count < DockSettings.MaximumItems, Pin,
                highlighted => { _dropHover = highlighted; Wake(); });
        }
        catch (DesktopShellException error) { _report("无法注册 Dock 拖放。", error); }
    }

    private nint Handle => _window.Handle;

    private void CreateGlass(DockComposition composition)
    {
        NativeWindow? window = null;
        try
        {
            window = new NativeWindow("DeskContainer Dock Backdrop", Popup, NoActivateTool | NoRedirectionBitmap,
                default, 0, static (message, _, _) => message switch
                {
                    0x0084 => -1, // HTTRANSPARENT
                    0x0021 => 3,  // MA_NOACTIVATE
                    0x0014 => 1,
                    _ => null,
                });
            _glass = composition.Attach(window.Handle);
            _glassWindow = window;
        }
        catch (Exception error)
        {
            window?.Dispose();
            AppLog.Write("WARN", "无法创建 Dock 磨砂底板，将使用纯色底板。", error);
        }
    }

    public void Apply(DockSettings settings)
    {
        bool updateItems = !_settings.ResolveItems().SequenceEqual(settings.ResolveItems()) || !_shown && _tiles.Count == 0;
        bool autoHideChanged = _settings.AutoHide != settings.AutoHide;
        _settings = settings;
        if (updateItems)
        {
            if (_press is not null) FinishPress(commit: false);
            SetItems(settings.ResolveItems());
        }
        if (autoHideChanged || !_shown && _lastFrame == 0)
        {
            _hidden = false;
            _hideAt = Environment.TickCount64 + 1150;
            if (settings.AutoHide) Win32.SetTimer(Handle, HideTimer, 75, 0);
            else Win32.KillTimer(Handle, HideTimer);
        }
        Wake();
    }

    public void UpdatePlacement(uint dpi)
    {
        if (!DockPlatform.TryGetTaskbar(out var taskbar, out _monitor, out _workArea, out uint edge)) return;
        int bottom = _workArea.Bottom;
        if (edge == 3 && taskbar.Height > 0) bottom = Math.Min(bottom, _monitor.Bottom - taskbar.Height);
        _anchor = bottom;
        if (_dpi != dpi)
        {
            _dpi = dpi;
            _resetLayout = true;
        }
        _animate = DockPlatform.AnimationsEnabled;
        _highContrast = DockPlatform.HighContrastEnabled;
        _light = GroupAppearanceSettings.IsSystemLight();
        _transparent = _glass is not null && !_highContrast && Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "EnableTransparency", 1) is not 0;
        Wake();
    }

    private void SetItems(IReadOnlyList<DockItem> items)
    {
        var available = new List<DockTile>(_tiles);
        _tiles.Clear();
        foreach (var item in items)
        {
            int found = available.FindIndex(tile => SameItem(tile.Item, item));
            if (found < 0) _tiles.Add(new DockTile(item));
            else
            {
                _tiles.Add(available[found]);
                available.RemoveAt(found);
            }
        }
        if (_hover is not null && !_tiles.Contains(_hover)) SetHover(null);
        if (_folder is not null && !_tiles.Contains(_folder)) CloseFolder();
        _ = RefreshIcons(items);
    }

    private async Task RefreshIcons(IReadOnlyList<DockItem> items)
    {
        try
        {
            await _assets.Refresh(items, path => _tiles.Any(tile => tile.Item.Kind == DockItemKind.ShellItem &&
                string.Equals(tile.Item.Target, path, StringComparison.OrdinalIgnoreCase)));
            if (!_disposed) Wake();
        }
        catch (Exception error) { if (!_disposed) _report("无法加载 Dock 图标。", error); }
    }

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0021: return 3; // MA_NOACTIVATE
            case 0x0200: MovePointer(); return 0;
            case 0x02a3:
                _tracking = false;
                _pointerOnDock = false;
                _hoverX = double.NaN;
                SetHover(null);
                Wake();
                return 0;
            case 0x0201:
            case 0x0203: BeginPress(); return 0;
            case 0x0202: ReleasePointer(); return 0;
            case 0x0205: ShowContextMenu(); return 0;
            case 0x001f: FinishPress(commit: false); return 0; // WM_CANCELMODE
            case 0x0215:
                if ((_press is not null || _pressedFan is not null) && Win32.GetAsyncKeyState(1) >= 0)
                    FinishPress(commit: false);
                return 0;
            case 0x0113:
                if (wp == FrameTimer) AdvanceFrame();
                if (wp == HideTimer) CheckHide();
                if (wp == LabelTimer)
                {
                    Win32.KillTimer(Handle, LabelTimer);
                    if (_press is null && _folder is null)
                    {
                        _label = _hover;
                        Wake();
                    }
                }
                return 0;
            default: return null;
        }
    }

    private void Wake()
    {
        if (_disposed || _running || _workArea.Width == 0) return;
        _lastFrame = Stopwatch.GetTimestamp();
        _running = Win32.SetTimer(Handle, FrameTimer, 15, 0) != 0;
        AdvanceFrame();
    }

    private void AdvanceFrame()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Clamp(Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 1d / 240, 1d / 20);
        _lastFrame = now;
        AdvancePress();
        bool active = Layout(elapsed);
        if (_slide.Value >= HiddenOffset - 0.5 && _hidden) HideWindows();
        else Draw();
        if (active || _press is not null) return;
        Win32.KillTimer(Handle, FrameTimer);
        _running = false;
    }

    private int HiddenOffset => Scale(76);

    private void CheckHide()
    {
        if (Win32.GetCursorPos(out var cursor) == 0) return;
        long now = Environment.TickCount64;
        int center = _origin.X + _width / 2;
        int reach = Math.Max(Scale(65), (int)_plateWidth.Value / 2);
        bool reveal = Math.Abs(cursor.X - center) <= reach &&
            cursor.Y >= _anchor - Scale(10) && cursor.Y < _anchor;
        bool over = _shown && (Contains(_plate, cursor.X - _origin.X, cursor.Y - _origin.Y) ||
            _tiles.Any(tile => Contains(tile.Bounds, cursor.X - _origin.X, cursor.Y - _origin.Y)));
        bool hold = _menuOpen || _folder is not null || _press is not null || _dropHover;
        if (over || reveal || hold) _hideAt = now + 620;
        bool hidden = _hidden ? !reveal && !hold : now >= _hideAt;
        if (_hidden == hidden) return;
        _hidden = hidden;
        if (hidden) SetHover(null);
        Wake();
    }

    private void HideWindows()
    {
        if (!_shown) return;
        Win32.ShowWindow(Handle, 0);
        if (_glassWindow is { } glass) Win32.ShowWindow(glass.Handle, 0);
        _glassBounds = default;
        _shown = false;
    }

    public void OnOutsideClick(nint clickedWindow)
    {
        if (!_menuOpen && clickedWindow != Handle && clickedWindow != _glassWindow?.Handle) CloseFolder();
    }

    private int Scale(double dip) => (int)Math.Round(dip * _dpi / 96);
    private static bool Contains(Win32.Rect bounds, int x, int y) =>
        x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom;

    private static bool SameItem(DockItem left, DockItem right) => left.Kind == right.Kind &&
        string.Equals(left.Target, right.Target, StringComparison.OrdinalIgnoreCase);

    private bool Animate(DockSpring spring, double target, double elapsed, double frequency, double damping = 1)
    {
        if (_animate) return spring.Step(target, elapsed, frequency, damping);
        spring.Reset(target);
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dropTarget?.Dispose();
        if (_press is not null && Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        _dragVisual?.Dispose();
        DisposeFolderTiles();
        _glass?.Dispose();
        _glassWindow?.Dispose();
        _window.Dispose();
        _canvas.Dispose();
        _assets.Dispose();
    }

    private sealed class DockTile(DockItem item)
    {
        public DockItem Item { get; } = item;
        public DockSpring Center { get; } = new();
        public DockSpring Size { get; } = new();
        public DockSpring Lift { get; } = new();
        public bool Ready { get; set; }
        public Win32.Rect Bounds { get; set; }
    }
}
